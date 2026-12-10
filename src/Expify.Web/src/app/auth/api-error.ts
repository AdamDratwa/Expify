import { HttpErrorResponse } from '@angular/common/http';

/** Turns an API error (ProblemDetails or ValidationProblem) into messages to show above a form. */
export function apiErrorMessages(error: unknown): string[] {
  if (error instanceof HttpErrorResponse && error.error && typeof error.error === 'object') {
    const body = error.error as { detail?: unknown; errors?: unknown };
    if (body.errors && typeof body.errors === 'object') {
      const messages = Object.values(body.errors as Record<string, unknown>)
        .flat()
        .filter((message): message is string => typeof message === 'string');
      if (messages.length > 0) {
        return messages;
      }
    }
    if (typeof body.detail === 'string' && body.detail.length > 0) {
      return [body.detail];
    }
  }
  return ['Something went wrong. Please try again.'];
}
