import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, throwError } from 'rxjs';
import { AuthService } from './auth.service';

/** Endpoints whose 401 is an expected answer, not an expired session. */
const IGNORED_401_URLS = ['/api/auth/login', '/api/auth/me'];

export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const auth = inject(AuthService);
  const router = inject(Router);

  return next(req).pipe(
    catchError((error: unknown) => {
      if (
        error instanceof HttpErrorResponse &&
        error.status === 401 &&
        req.url.startsWith('/api/') &&
        !IGNORED_401_URLS.includes(req.url)
      ) {
        auth.clearUser();
        void router.navigateByUrl('/sign-in');
      }
      return throwError(() => error);
    }),
  );
};
