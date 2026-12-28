import { HttpInterceptorFn } from '@angular/common/http';
import { authInterceptor } from '@core/auth/auth.interceptor';
import { baseUrlInterceptor } from './base-url.interceptor';
import { errorInterceptor } from './error.interceptor';
import { passwordRequiredInterceptor } from './password-required.interceptor';

export const APP_HTTP_INTERCEPTORS: HttpInterceptorFn[] = [
  baseUrlInterceptor,
  passwordRequiredInterceptor,
  authInterceptor,
  errorInterceptor,
];
