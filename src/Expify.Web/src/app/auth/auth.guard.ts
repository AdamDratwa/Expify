import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService } from './auth.service';

/** Lets signed-in users through; sends everyone else to /sign-in. */
export const authGuard: CanActivateFn = async () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  await auth.loadMe();
  return auth.user() ? true : router.parseUrl('/sign-in');
};

/** Keeps signed-in users away from the sign-in and register forms. */
export const guestGuard: CanActivateFn = async () => {
  const auth = inject(AuthService);
  const router = inject(Router);
  await auth.loadMe();
  return auth.user() ? router.parseUrl('') : true;
};
