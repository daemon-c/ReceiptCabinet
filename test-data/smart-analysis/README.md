# Fictional smart-analysis test pack

These PNGs are synthetic documents for local testing only. They contain no real vendors, accounts, or transactions.

To test the new workflow:

1. Run the Windows build and open the Scan tab.
2. Select the six PNG files in this folder and process them together.
3. Open Documents and inspect the item breakdown on each filed document.
4. Open Analysis and verify category totals, debit/credit totals, and purchased-item quantities.
5. Try a date range such as `2026-12-20` through `2026-12-23`.
6. Confirm the ambiguous document is marked for review.

Expected examples:

- The grocery receipt should identify 8 tomatoes and total them at $10.00.
- The dining receipt should appear under Dining.
- The giving receipt should appear under Giving / Tithing.
- The utility invoice should appear under Utilities.
- The refund should contribute to Credits / Refunds.
- The ambiguous document should remain a review candidate.
