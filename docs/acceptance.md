# Release acceptance tests for the accounting core

The Ecosys Finance Development Plan (section 11) lists thirteen tests the accounting core must pass before release. Each one is covered by automated tests that run on every pull request ([backend workflow](../.github/workflows/backend.yml)). The list below names them, so a reviewer can read the test behind each claim.

| # | The plan requires | Covered by |
|---|---|---|
| 1 | Journals cannot be posted unless debits equal credits | `JournalPostingTests` (domain), `JournalWorkflowTests.Unbalanced_journal_cannot_be_submitted`, `Unbalanced_base_currency_journal_cannot_be_submitted`, `IsolationAndIntegrityTests.Database_refuses_an_unbalanced_posted_journal_at_commit` (the database itself refuses one written around the application) |
| 2 | Posted transactions cannot be silently edited or deleted | `Posted_journal_cannot_be_edited_or_deleted`, `Posted_journal_cannot_be_edited_or_posted_again`, `Database_refuses_changes_to_posted_journals_even_for_the_table_owner` |
| 3 | Reversals preserve original transactions and audit history | `Reversal_cancels_the_original_and_cannot_be_repeated`, `Reversal_nets_the_original_to_zero_on_every_account_and_currency`, `Reversal_cannot_be_dated_before_the_original`, `Journal_changes_are_in_the_audit_trail`, `App_role_cannot_rewrite_the_audit_trail` |
| 4 | Trial balance agrees with general ledger balances | `ReportReconciliationTests.Trial_balance_ledgers_and_statements_reconcile_to_the_posted_lines`: every account's trial balance figure equals its ledger closing balance and the sum of its posted journal lines read straight from the database, mid-year, at year end and after year-end close. Also `Trial_balance_balances_after_random_postings_and_reversals` (500 random journals) |
| 5 | Balance sheet balances | `ReportReconciliationTests` (totals rebuilt from the trial balance by account type), `Profit_and_loss_and_balance_sheet_follow_the_postings`, `Year_end_close_moves_profit_to_retained_earnings_and_can_be_reopened` |
| 6 | Invoice posting creates the correct ledger entries | `Invoice_journal_balances_with_vat_per_line`, `Invoice_posts_vat_per_line_and_receipt_records_withholding_vat`, `Credit_note_corrects_its_invoice_and_cannot_exceed_it`, `Goods_received_accrue_to_grni_and_the_bill_clears_it` |
| 7 | Partial payments and allocations work correctly | `Ageing_and_statement_show_partial_settlement_as_at_any_date`, `Allocation_cannot_exceed_what_is_outstanding_or_unallocated`, `Final_allocation_clears_the_remaining_base_exactly`, `Reversed_allocation_restores_both_sides` |
| 8 | Bank reconciliation identifies matched and unmatched items | `Statement_import_matches_books_bank_charges_and_reconciles`, `Missed_mpesa_callbacks_are_found_on_the_statement_and_recovered` |
| 9 | Closed periods reject unauthorised postings | `Closed_period_refuses_postings_until_reopened_with_a_reason`, `Reopening_needs_its_own_permission`, `Period_with_journals_awaiting_approval_cannot_close`, `Sub_ledgers_close_one_at_a_time_and_reopen_only_in_an_open_period` |
| 10 | Users cannot access another tenant's data | `Another_tenant_cannot_see_or_post_to_a_company`, `RowLevelSecurityTests` (every tenant table forces row-level security; the application role sees and writes only its own tenant) |
| 11 | Duplicate integration messages do not create duplicate postings | `System_posting_is_idempotent_by_key`, `Concurrent_retries_of_one_posting_create_exactly_one_journal`, `Reusing_a_key_for_a_different_posting_is_refused`, `Inbox_posts_events_once_holds_failures_for_mapping_and_retries` |
| 12 | Reports reconcile to underlying ledger data | `ReportReconciliationTests`: each balance sheet line is its account's balance, profit and loss equals the revenue and expense movement on the posted lines (closing journal excluded) and the unclosed profit on the balance sheet, and the cash flow's closing cash equals the cash and bank balances. Also `Vat_return_nets_credit_notes_and_withholding_credits_and_agrees_with_the_ledger`, `Asset_lifecycle_posts_depreciation_and_disposal_and_reconciles_to_the_ledger`, the sub-ledger control reconciliations |
| 13 | Backup restoration has been tested | The `backup-restore` job in the backend workflow loads sample books, backs them up with `deploy/backup/backup.sh` and restores them with `deploy/backup/restore-test.sh`, which checks the copy against the backup's manifest. The production-volume drills are recorded in [operations.md](operations.md) |

## Not covered by code

The plan also requires review by qualified people before production use. These are for the business to arrange and are not proven by any test here:

- An accountant reviewing the posting rules against realistic scenarios.
- A tax adviser confirming the Kenyan tax rates and treatments ([checklist](compliance.md#tax-adviser-review-checklist)).
- KRA eTIMS certification of the live client, and ODPC registration ([go-live actions](external-actions.md)).
