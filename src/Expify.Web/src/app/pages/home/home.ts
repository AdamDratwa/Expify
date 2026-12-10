import { Component, inject, signal } from '@angular/core';
import { AuthService } from '../../auth/auth.service';

@Component({
  selector: 'app-home',
  templateUrl: './home.html',
})
export class Home {
  private readonly auth = inject(AuthService);

  protected readonly user = this.auth.user;
  protected readonly pending = signal(false);

  protected async signOut(): Promise<void> {
    this.pending.set(true);
    try {
      await this.auth.logout();
    } finally {
      this.pending.set(false);
    }
  }
}
