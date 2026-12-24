# Resubmitted resolved records and sender history

- Once confirmed, the original code and reason survive all intake field changes. The list displays `Hồ sơ trùng`.

- On confirmation, intake fills nonblank sender and case fields from the selected original, including notes and expected result date. The new code, received date, source, receiver and attachments stay unchanged. Only the main Save action persists the new record.

Updated: 2026-09-13. This business behavior was explicitly approved by the user.

- While entering a new record, a 400 ms check starts once sender name is present. `GetSenderRecords(draft)` searches the full history without a ±30-day limit. Only normalized sender name is compared. A small inline notice opens `SenderHistoryDialog`; ignoring it and using the main Save action creates an ordinary new intake.
- The sender-history grid uses five explicit columns; the Status column fills the remaining width so no blank pseudo-column appears. Its grid lines, cell spacing, and selected-row palette match the Record List. Selecting a row highlights only the row area (`#EAF2FF` background plus border); the text color stays the normal text color — the previous blue selected-text trigger and `SystemColors.*HighlightTextBrush` overrides were removed. Active and inactive selection brushes are identical, keeping the selected row highlighted when the application loses focus.
- The dialog has Cancel and `Xác nhận hồ sơ trùng`; it no longer offers Save-as-new because ordinary saving remains on the main form. The primary action is enabled only when the selected row is an original record, and is disabled for a resubmission row. `Lý do gửi lại *` remains required. Confirmation stages the original/reason and returns to the form; the main Save action performs required-field validation and persistence.
- Saving as a new intake creates `Mới tiếp nhận`. Saving against an eligible record requires a reason, creates a new code with `Đã giải quyết — hồ sơ gửi lại`, links `OriginalRecordCode`, and creates no fake `ProcessHistories` or result documents. No intake fields are compared again after explicit confirmation. The target must not be trashed or itself a resubmission; its status does not matter.
- The application never decides duplicate content automatically. The operator must confirm the same matter and no new circumstances. Resubmitted or trashed records cannot be originals; since 2026-09-29 the original may be in any status, including in-progress cases (the resubmission then continues through the original via the classify redirect).
- Duplicate-check normalization trims/collapses spaces, removes accents, and ignores case. Phone normalization keeps digits and maps +84/0084 to 0. Sender-ID resolution remains a separate persistence concern and keeps its existing strict identity rules.
- The server resolves `SenderId`; it does not trust arbitrary client IDs. Existing matching records are assigned in the save transaction. Editing identifying fields re-resolves identity. There is no sender-merge UI.
- Record details show only the viewed group: the independent original plus resubmissions linked to that original. Intake matching still searches the sender's complete history.
- Resubmissions count toward intake totals, status distribution, lists, and export, but not resolved totals, processing progress, staff KPI, overdue counts, or the queue. Updated 2026-09-29: the classify action is shown on resubmission rows; clicking it opens the processing detail of the linked original record (via `RecentRecord.OriginalRecordCode`) and the processing page displays an amber note that the work happens on the original record. The resubmission record itself still cannot be processed directly, while an original with linked resubmissions can now be reprocessed/reopened through this flow (the former reopen block in `UpdateProcessingRecord` was removed).
- Editing retains the original link/reason without rechecking sender or case fields. An original with linked resubmissions still cannot be deleted, renumbered, or have identity/matter fields changed.
- Schema adds `Records.SenderId`, `OriginalRecordCode`, `ResubmissionReason` and two indexes through idempotent migration.
- LAN routes: `records/sender-history` and `records/save-resubmission`. Client and server must be updated together.

Popup behavior:
- The former Window/ShowDialog flow is now an overlay inside `RecordInputView`; the form is locked while open and Escape/×/Cancel closes it without clearing the form.
- It auto-selects an eligible original, not simply the newest row. The whole row is selectable, commands live in the ViewModel, and ineligibility/missing-reason messages appear inline.
- A server failure leaves the overlay open. Success closes it and updates the form without an extra success dialog.

Files: record models, data-service abstraction/implementation, LAN server, record input/list/processing ViewModels, sender-history dialog, record input/list XAML, and `StatusToBrushConverter.cs`.

Tests: `RecordResubmissionTests.cs` and `RecordResubmissionViewModelTests.cs`. Migration tests use database copies; WPF previews use synthetic data. The latest historical verification was 74 passing tests (40 unit/ViewModel, 33 integration, 1 UI smoke).
