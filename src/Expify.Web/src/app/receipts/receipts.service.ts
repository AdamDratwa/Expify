import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { MonthlySummary, Receipt, ReceiptDraft } from './receipt';

@Injectable({ providedIn: 'root' })
export class ReceiptsService {
  private readonly http = inject(HttpClient);
  private categoriesRequest: Promise<string[]> | null = null;

  /** The fixed category list; fetched once and shared. A failed request is retried next call. */
  categories(): Promise<string[]> {
    this.categoriesRequest ??= firstValueFrom(
      this.http.get<string[]>('/api/receipts/categories'),
    ).catch((error: unknown) => {
      this.categoriesRequest = null;
      throw error;
    });
    return this.categoriesRequest;
  }

  /** Reads the receipt fields from a photo. Stores nothing. */
  extract(photo: Blob): Promise<ReceiptDraft> {
    const body = new FormData();
    body.append('photo', photo, 'receipt.jpg');
    return firstValueFrom(this.http.post<ReceiptDraft>('/api/receipts/extract', body));
  }

  /** Saves the photo with the reviewed fields and returns the saved receipt. */
  save(photo: Blob, receipt: ReceiptDraft): Promise<Receipt> {
    const body = new FormData();
    body.append('photo', photo, 'receipt.jpg');
    body.append('receipt', JSON.stringify(receipt));
    return firstValueFrom(this.http.post<Receipt>('/api/receipts', body));
  }

  get(id: string): Promise<Receipt> {
    return firstValueFrom(this.http.get<Receipt>(`/api/receipts/${encodeURIComponent(id)}`));
  }

  /** The spending summary for one calendar month; `month` is `yyyy-MM`. */
  monthlySummary(month: string): Promise<MonthlySummary> {
    return firstValueFrom(
      this.http.get<MonthlySummary>('/api/receipts/monthly-summary', { params: { month } }),
    );
  }

  photoUrl(id: string): string {
    return `/api/receipts/${encodeURIComponent(id)}/photo`;
  }
}
