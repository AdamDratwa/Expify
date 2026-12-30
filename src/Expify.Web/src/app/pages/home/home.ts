import { Component, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { apiErrorMessages } from '../../auth/api-error';
import { AuthService } from '../../auth/auth.service';
import { formatAmount } from '../../receipts/money';
import {
  currentMonth,
  isValidMonth,
  monthLabel,
  nextMonth,
  previousMonth,
} from '../../receipts/month';
import { MonthlySummary } from '../../receipts/receipt';
import { ReceiptsService } from '../../receipts/receipts.service';

@Component({
  selector: 'app-home',
  imports: [RouterLink],
  templateUrl: './home.html',
})
export class Home {
  private readonly auth = inject(AuthService);
  private readonly receipts = inject(ReceiptsService);
  private readonly router = inject(Router);

  protected readonly user = this.auth.user;
  protected readonly pending = signal(false);

  protected readonly month = signal(currentMonth());
  protected readonly summary = signal<MonthlySummary | null>(null);
  protected readonly errors = signal<string[]>([]);
  protected readonly formatAmount = formatAmount;

  protected readonly label = computed(() => monthLabel(this.month()));
  protected readonly canGoBack = computed(() => isValidMonth(previousMonth(this.month())));
  protected readonly canGoForward = computed(() => this.month() < currentMonth());

  protected readonly receiptCountText = computed(() => {
    const count = this.summary()?.receiptCount ?? 0;
    return count === 1 ? '1 receipt' : `${count} receipts`;
  });

  /** One row per category in API order; the bar is the amount against the largest positive one. */
  protected readonly rows = computed(() => {
    const categories = this.summary()?.categories ?? [];
    const grosz = categories.map((row) => Math.round(row.amount * 100));
    const largest = Math.max(0, ...grosz);
    return categories.map((row, index) => ({
      category: row.category,
      amount: formatAmount(row.amount),
      percent: largest > 0 && grosz[index] > 0 ? (grosz[index] / largest) * 100 : 0,
    }));
  });

  constructor() {
    // The same instance is reused when only the query string changes, so follow the stream.
    inject(ActivatedRoute)
      .queryParamMap.pipe(takeUntilDestroyed())
      .subscribe((params) => {
        const month = params.get('month');
        void this.load(isValidMonth(month) ? month : currentMonth());
      });
  }

  protected showPrevious(): void {
    void this.router.navigate(['/'], { queryParams: { month: previousMonth(this.month()) } });
  }

  protected showNext(): void {
    void this.router.navigate(['/'], { queryParams: { month: nextMonth(this.month()) } });
  }

  protected async signOut(): Promise<void> {
    this.pending.set(true);
    try {
      await this.auth.logout();
    } finally {
      this.pending.set(false);
    }
  }

  private async load(month: string): Promise<void> {
    this.month.set(month);
    this.summary.set(null);
    this.errors.set([]);
    try {
      const summary = await this.receipts.monthlySummary(month);
      // A response for a month that is no longer shown (quick prev/next clicks) is dropped.
      if (this.month() === month) {
        this.summary.set(summary);
      }
    } catch (error) {
      if (this.month() === month) {
        this.errors.set(apiErrorMessages(error));
      }
    }
  }
}
