import { HttpErrorResponse } from '@angular/common/http';
import { Component, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import {
  AbstractControl,
  FormArray,
  FormBuilder,
  FormControl,
  FormGroup,
  ReactiveFormsModule,
  ValidationErrors,
  ValidatorFn,
  Validators,
} from '@angular/forms';
import { Router } from '@angular/router';
import { apiErrorMessages } from '../../auth/api-error';
import { resizeForUpload } from '../../receipts/image-resize';
import { amountToText, formatGrosz, groszToAmount, parseGrosz } from '../../receipts/money';
import { ReceiptDraft, ReceiptItemDraft } from '../../receipts/receipt';
import { ReceiptsService } from '../../receipts/receipts.service';

type Step = 'pick' | 'reading' | 'failed' | 'review' | 'saving';

type ItemForm = FormGroup<{
  name: FormControl<string>;
  price: FormControl<string>;
  category: FormControl<string>;
}>;

const CURRENCY = 'PLN';
const COULD_NOT_READ = "We couldn't read this receipt.";
/** Extract statuses whose server message is shown as is; any other failure gets COULD_NOT_READ. */
const SHOWN_EXTRACT_STATUSES = [400, 413, 429];

/** A blank value passes (Validators.required reports it); otherwise the amount must parse. */
function amountValidator(rule: 'positive' | 'nonZero'): ValidatorFn {
  return (control: AbstractControl<string>): ValidationErrors | null => {
    if (!control.value?.trim()) {
      return null;
    }
    const grosz = parseGrosz(control.value);
    if (grosz === null) {
      return { amount: true };
    }
    if (rule === 'positive' && grosz <= 0) {
      return { positive: true };
    }
    if (rule === 'nonZero' && grosz === 0) {
      return { nonZero: true };
    }
    return null;
  };
}

@Component({
  selector: 'app-add-receipt',
  imports: [ReactiveFormsModule],
  templateUrl: './add-receipt.html',
})
export class AddReceipt {
  private readonly receipts = inject(ReceiptsService);
  private readonly router = inject(Router);
  private readonly fb = inject(FormBuilder).nonNullable;

  /** The resized photo: sent to extract, re-sent by "Try again", and saved with the receipt. */
  private photo: Blob | null = null;

  protected readonly step = signal<Step>('pick');
  protected readonly pickError = signal<string | null>(null);
  protected readonly failMessage = signal(COULD_NOT_READ);
  protected readonly errors = signal<string[]>([]);
  protected readonly categories = signal<string[]>([]);
  protected readonly categoriesFailed = signal(false);
  protected readonly currency = signal(CURRENCY);
  protected readonly isPln = computed(() => this.currency() === CURRENCY);

  protected readonly form = this.fb.group({
    store: [''],
    purchaseDate: ['', Validators.required],
    total: ['', [Validators.required, amountValidator('positive')]],
    items: new FormArray<ItemForm>([]),
  });
  protected readonly items = this.form.controls.items;

  /** Ticks on every value or status change, so the computeds below follow the form. */
  private readonly formEvents = toSignal(this.form.events, { initialValue: null });

  protected readonly summary = computed(() => {
    this.formEvents();
    const items = this.items.controls.reduce(
      (sum, item) => sum + (parseGrosz(item.controls.price.value) ?? 0),
      0,
    );
    const total = parseGrosz(this.form.controls.total.value) ?? 0;
    const difference = items - total;
    return {
      items: formatGrosz(items),
      total: formatGrosz(total),
      difference: formatGrosz(difference),
      balanced: difference === 0,
    };
  });

  /** Why Save is disabled, or null when it can be pressed. */
  protected readonly saveBlocker = computed(() => {
    this.formEvents();
    if (this.step() !== 'review') {
      return null;
    }
    if (!this.isPln()) {
      return 'Only receipts in PLN can be saved.';
    }
    if (this.items.length === 0) {
      return 'Add at least one item.';
    }
    if (this.form.invalid) {
      return 'Fill in every required field.';
    }
    if (!this.summary().balanced) {
      return 'The item prices must add up to the total.';
    }
    return null;
  });
  protected readonly canSave = computed(
    () => this.step() === 'review' && this.saveBlocker() === null,
  );

  private readonly categoriesReady: Promise<string[]> = this.receipts.categories().then(
    (categories) => {
      this.categories.set(categories);
      return categories;
    },
    () => {
      this.categoriesFailed.set(true);
      return [];
    },
  );

  protected async onPhotoChosen(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    // Cleared so choosing the same file again still fires a change.
    input.value = '';
    if (!file) {
      return;
    }
    this.pickError.set(null);
    try {
      this.photo = await resizeForUpload(file);
    } catch {
      this.pickError.set('This photo could not be opened. Choose a JPEG, PNG or WebP photo.');
      return;
    }
    await this.extract();
  }

  protected async extract(): Promise<void> {
    if (!this.photo) {
      this.chooseAnother();
      return;
    }
    this.step.set('reading');
    try {
      const draft = await this.receipts.extract(this.photo);
      const categories = await this.categoriesReady;
      this.fill(draft, categories);
      // Show what the extraction left missing or invalid straight away.
      this.form.markAllAsTouched();
      this.step.set('review');
    } catch (error) {
      this.failMessage.set(extractErrorMessage(error));
      this.step.set('failed');
    }
  }

  protected chooseAnother(): void {
    this.photo = null;
    this.errors.set([]);
    this.pickError.set(null);
    this.step.set('pick');
  }

  protected async enterManually(): Promise<void> {
    const categories = await this.categoriesReady;
    this.fill(null, categories);
    this.step.set('review');
  }

  protected addItem(): void {
    this.items.push(this.newItem(null, []));
  }

  protected removeItem(index: number): void {
    this.items.removeAt(index);
  }

  protected async save(): Promise<void> {
    if (!this.photo || !this.canSave()) {
      this.form.markAllAsTouched();
      return;
    }
    const value = this.form.getRawValue();
    const receipt: ReceiptDraft = {
      store: value.store.trim() || null,
      purchaseDate: value.purchaseDate,
      currency: this.currency(),
      total: groszToAmount(parseGrosz(value.total)!),
      items: value.items.map((item) => ({
        name: item.name.trim(),
        price: groszToAmount(parseGrosz(item.price)!),
        category: item.category,
      })),
    };

    this.errors.set([]);
    this.step.set('saving');
    this.form.disable();
    try {
      const saved = await this.receipts.save(this.photo, receipt);
      await this.router.navigate(['/receipts', saved.id]);
    } catch (error) {
      this.errors.set(apiErrorMessages(error));
      this.form.enable();
      this.step.set('review');
    }
  }

  /** Resets the form from an extraction, or to one empty item row when draft is null. */
  private fill(draft: ReceiptDraft | null, categories: string[]): void {
    this.errors.set([]);
    this.currency.set(draft?.currency?.trim().toUpperCase() || CURRENCY);
    this.form.reset();
    this.items.clear();
    this.form.patchValue({
      store: draft?.store?.trim() ?? '',
      purchaseDate: draft?.purchaseDate ?? '',
      total: amountToText(draft?.total),
    });
    const items = draft?.items?.length ? draft.items : [null];
    for (const item of items) {
      this.items.push(this.newItem(item, categories));
    }
  }

  /** An unknown or missing category is left empty, so the user has to choose one. */
  private newItem(item: ReceiptItemDraft | null, categories: string[]): ItemForm {
    const category = item?.category && categories.includes(item.category) ? item.category : '';
    return this.fb.group({
      name: [item?.name?.trim() ?? '', [Validators.required, Validators.pattern(/\S/)]],
      price: [amountToText(item?.price), [Validators.required, amountValidator('nonZero')]],
      category: [category, Validators.required],
    });
  }
}

function extractErrorMessage(error: unknown): string {
  if (error instanceof HttpErrorResponse && SHOWN_EXTRACT_STATUSES.includes(error.status)) {
    const detail = (error.error as { detail?: unknown } | null)?.detail;
    if (typeof detail === 'string' && detail.length > 0) {
      return detail;
    }
  }
  return COULD_NOT_READ;
}
