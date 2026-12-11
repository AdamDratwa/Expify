import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';

export interface AuthUser {
  email: string;
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly currentUser = signal<AuthUser | null>(null);
  private meRequest: Promise<void> | null = null;

  readonly user = this.currentUser.asReadonly();

  /** Calls GET /api/auth/me once; concurrent and later callers share the same result. */
  loadMe(): Promise<void> {
    this.meRequest ??= firstValueFrom(this.http.get<AuthUser>('/api/auth/me')).then(
      (user) => this.currentUser.set({ email: user.email }),
      (error: unknown) => {
        // 401 means signed out, and that result is cached. Any other failure also leaves the
        // user signed out, but is not cached so the next navigation retries.
        this.currentUser.set(null);
        if (!(error instanceof HttpErrorResponse && error.status === 401)) {
          this.meRequest = null;
        }
      },
    );
    return this.meRequest;
  }

  async login(email: string, password: string): Promise<void> {
    const user = await firstValueFrom(
      this.http.post<AuthUser>('/api/auth/login', { email, password }),
    );
    this.setSignedIn(user);
  }

  async register(email: string, password: string): Promise<void> {
    const user = await firstValueFrom(
      this.http.post<AuthUser>('/api/auth/register', { email, password }),
    );
    this.setSignedIn(user);
  }

  async logout(): Promise<void> {
    try {
      await firstValueFrom(this.http.post<void>('/api/auth/logout', null));
    } finally {
      this.clearUser();
      await this.router.navigateByUrl('/sign-in');
    }
  }

  /** Marks the user as signed out without calling the API (used after a 401). */
  clearUser(): void {
    this.currentUser.set(null);
    this.meRequest = Promise.resolve();
  }

  private setSignedIn(user: AuthUser): void {
    this.currentUser.set({ email: user.email });
    this.meRequest = Promise.resolve();
  }
}
