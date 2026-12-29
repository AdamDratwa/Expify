import { Routes } from '@angular/router';
import { authGuard, guestGuard } from './auth/auth.guard';

export const routes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    canActivate: [authGuard],
    loadComponent: () => import('./pages/home/home').then((m) => m.Home),
  },
  {
    path: 'sign-in',
    canActivate: [guestGuard],
    loadComponent: () => import('./pages/sign-in/sign-in').then((m) => m.SignIn),
  },
  {
    path: 'register',
    canActivate: [guestGuard],
    loadComponent: () => import('./pages/register/register').then((m) => m.Register),
  },
  {
    path: 'receipts/new',
    canActivate: [authGuard],
    loadComponent: () => import('./pages/add-receipt/add-receipt').then((m) => m.AddReceipt),
  },
  {
    path: 'receipts/:id',
    canActivate: [authGuard],
    loadComponent: () => import('./pages/receipt/receipt').then((m) => m.ReceiptPage),
  },
  { path: '**', redirectTo: '' },
];
