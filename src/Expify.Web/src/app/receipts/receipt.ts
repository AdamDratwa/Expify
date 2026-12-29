/** One item as the review form sees it: the extract response, or the reviewed item sent on save. */
export interface ReceiptItemDraft {
  name: string | null;
  price: number | null;
  category: string | null;
}

/**
 * Receipt fields as the review form sees them: the extract response (any field may be null), and
 * the `receipt` field of a save. `purchaseDate` is `yyyy-MM-dd`.
 */
export interface ReceiptDraft {
  store: string | null;
  purchaseDate: string | null;
  currency: string | null;
  total: number | null;
  items: ReceiptItemDraft[] | null;
}

export interface ReceiptItem {
  name: string;
  price: number;
  category: string;
}

/** A saved receipt, as returned by save and by GET /api/receipts/{id}. */
export interface Receipt {
  id: string;
  store: string | null;
  /** `yyyy-MM-dd`. */
  purchaseDate: string;
  currency: string;
  total: number;
  /** In printed order. */
  items: ReceiptItem[];
}
