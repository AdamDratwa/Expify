import { HttpErrorResponse } from '@angular/common/http';
import { Component, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { apiErrorMessages } from '../../auth/api-error';
import { formatAmount } from '../../receipts/money';
import { monthLabel } from '../../receipts/month';
import { Receipt } from '../../receipts/receipt';
import { ReceiptsService } from '../../receipts/receipts.service';

@Component({
  selector: 'app-receipt',
  imports: [RouterLink],
  templateUrl: './receipt.html',
})
export class ReceiptPage {
  private readonly receipts = inject(ReceiptsService);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';

  protected readonly receipt = signal<Receipt | null>(null);
  protected readonly notFound = signal(false);
  protected readonly errors = signal<string[]>([]);
  protected readonly photoUrl = this.receipts.photoUrl(this.id);
  protected readonly formatAmount = formatAmount;
  protected readonly monthLabel = monthLabel;

  /** The `yyyy-MM` month the receipt counts in. */
  protected receiptMonth(receipt: Receipt): string {
    return receipt.purchaseDate.slice(0, 7);
  }

  constructor() {
    void this.load();
  }

  private async load(): Promise<void> {
    try {
      this.receipt.set(await this.receipts.get(this.id));
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.status === 404) {
        this.notFound.set(true);
      } else {
        this.errors.set(apiErrorMessages(error));
      }
    }
  }
}
