# Requirements to test traceability matrix

Document ID: ERPB-TM-001 · Version 1.0 · Traces [ERPB-REQ-001](requirements.md) to the tests in this repository.

Test levels:

- **UT**: unit test in `tests/ErpBridge.UnitTests`. No I/O.
- **IT**: integration test in `tests/ErpBridge.IntegrationTests`. Runs against a real SQL Server 2022 or PostgreSQL 17 container (Testcontainers) and the real mock services in memory. CI runs every IT on both databases.
- **LT**: the load and fault test in `tools/ErpBridge.LoadTest`. Results are in [results/](results/).
- **CI**: the compose smoke test job in `.github/workflows/ci.yml`.
- **MV**: manual verification in the portal, recorded by the screenshots in [screenshots/](screenshots/).

Class names are abbreviated: `Sync` = `SyncEngineTests`, `Api` = `ApiTests`, `RecIT` = integration `ReconciliationTests`, `RecUT` = unit `ReconciliationTests`, `Validator` = `StoreOrderValidatorTests`, `Backoff` = `BackoffAndRetryTests`, `Mock` = `MockAndClientTests`, `Sec` = `SecurityTests`.

| Req | Risk | Test(s) | Level |
|---|---|---|---|
| SYNC-01 | High | Every store order is in the ERP or the dead-letter table after drain (orders generated = imported + still-open inbound dead letters) | LT |
| SYNC-02 | High | `Sync.Import_writes_order_lines_stock_reservation_and_outbox_in_one_transaction`; `Sync.Failure_inside_the_import_transaction_leaves_no_partial_order` | IT |
| SYNC-03 | High | `Sync.Duplicate_deliveries_in_the_feed_are_written_once`; `Sync.Concurrent_imports_of_the_same_order_write_it_once`; duplicate ERP orders = 0 under load | IT, LT |
| SYNC-04 | High | `Validator.*` (9 cases); `Sync.Bad_payload_is_dead_lettered_and_replay_recovers_it_once_the_source_is_clean` | UT, IT |
| SYNC-05 | Medium | `Sync.Order_with_insufficient_stock_is_imported_on_hold_without_outbound_messages` | IT |
| SYNC-06 | High | `Sync.Import_writes_order_lines_stock_reservation_and_outbox_in_one_transaction`; `Sync.Failure_inside_the_import_transaction_leaves_no_partial_order` | IT |
| SYNC-07 | High | `Mock.Same_key_returns_the_original_record_and_creates_nothing`; `Mock.Concurrent_calls_with_one_key_create_exactly_one_record`; `Sync.Retry_after_a_timeout_that_was_processed_does_not_create_a_duplicate`; duplicate partner records = 0 under load | UT, IT, LT |
| SYNC-08 | High | `Backoff.Delay_doubles_with_each_attempt_without_jitter`; `Backoff.Delay_is_capped_at_the_maximum`; `Backoff.Jitter_stays_within_the_configured_band`; `Backoff.Attempt_numbers_start_at_one`; `Backoff.Transient_failures_are_retried_until_success`; `Mock.Server_errors_are_transient_and_client_errors_are_not`; `Mock.Timeouts_and_unreadable_responses_are_transient` | UT |
| SYNC-09 | High | `Backoff.Permanent_failures_are_not_retried`; `Backoff.Gives_up_after_max_attempts_and_rethrows_the_last_error`; `Sync.Outage_exhausts_retries_into_dead_letter_and_replay_recovers_after_it_ends`; `Sync.Request_rejected_by_the_partner_is_dead_lettered_without_retrying` | UT, IT |
| SYNC-10 | Medium | `Sync.Outbox_delivery_marks_shipment_sent_invoice_posted_and_order_completed` | IT |
| SYNC-11 | Medium | `Sync.Paused_channel_is_not_dispatched`; `Api.Admin_can_pause_a_channel_and_the_change_is_audited` | IT |
| DLQ-01 | High | `Sync.Bad_payload_is_dead_lettered_and_replay_recovers_it_once_the_source_is_clean`; `Sync.Outage_exhausts_retries_into_dead_letter_and_replay_recovers_after_it_ends`; dead-letter screen | IT, MV |
| DLQ-02 | High | `Sync.Bad_payload_is_dead_lettered_and_replay_recovers_it_once_the_source_is_clean`; `Sync.Outage_exhausts_retries_into_dead_letter_and_replay_recovers_after_it_ends`; `Api.Operator_replay_is_applied_and_audited_with_the_operators_name`; replay-all under load | IT, LT |
| DLQ-03 | Medium | `Api.Resolving_a_dead_letter_requires_a_note` | IT |
| DLQ-04 | Low | `Sync.Good_delivery_closes_an_open_dead_letter_left_by_an_earlier_bad_copy` | IT |
| REC-01 | High | `Mock.Next_run_is_later_today_when_the_time_has_not_passed`; `Mock.Next_run_is_tomorrow_when_the_time_has_passed`; `RecIT.Reconciliation_finds_every_injected_difference` | UT, IT |
| REC-02 | High | `RecUT.*` engine cases (9); `RecIT.Reconciliation_finds_every_injected_difference`; found vs injected under load | UT, IT, LT |
| REC-03 | Medium | `RecUT.Writes_header_and_one_row_per_mismatch`; `RecUT.Escapes_values_safely`; `Api.Reconciliation_report_downloads_as_csv` | UT, IT |
| REC-04 | High | `RecIT.Reconciliation_run_is_marked_failed_when_a_partner_stays_down` | IT |
| SEC-01 | High | `Api.Api_requires_a_signed_in_user`; `Api.Health_endpoint_is_public` | IT |
| SEC-02 | High | `Api.Viewer_can_read_but_cannot_replay`; `Api.Audit_log_is_admin_only`; `Api.Admin_can_pause_a_channel_and_the_change_is_audited`; `Sec.Token_carries_username_and_role`; `Sec.Short_signing_key_is_refused` | UT, IT |
| SEC-03 | High | `Sec.Correct_password_verifies`; `Sec.Wrong_password_does_not_verify`; `Sec.Same_password_gets_a_different_salt_each_time`; `Sec.Malformed_hashes_never_verify`; `Api.Login_attempts_are_rate_limited` | UT, IT |
| AUD-01 | High | `Api.Login_returns_a_token_with_the_users_role_and_is_audited`; `Api.Wrong_password_is_rejected_and_audited`; `Api.Operator_replay_is_applied_and_audited_with_the_operators_name`; `Api.Admin_can_pause_a_channel_and_the_change_is_audited`; `Sync.Bad_payload_is_dead_lettered_and_replay_recovers_it_once_the_source_is_clean` | IT |
| UI-01 | Low | `Api.Dashboard_summary_reports_per_system_statistics`; dashboard screen | IT, MV |
| UI-02 | Medium | `Api.Viewer_can_read_but_cannot_replay`; sync log, dead-letter, reconciliation and audit screens | IT, MV |
| OPS-01 | Low | Compose smoke test (build images, start stack, log in, read dashboard through nginx) | CI |
| OPS-02 | Medium | Integration job matrix `SqlServer` and `Postgres` | IT, CI |
| OPS-03 | Medium | `Api.Database_is_migrated_and_seeded` | IT |

## Coverage summary

All 28 requirements trace to at least one automated test except UI-01 and UI-02, whose screen behaviour is checked by manual verification (the API behind them is tested automatically). Every High-risk requirement has at least one integration test against a real database.

## Tests that do not trace to a requirement

`Mock.Zero_rates_never_inject`, `Mock.Injected_rate_is_close_to_the_configured_rate`, `Mock.Outage_rejects_every_request_until_it_ends` and `Mock.Invalid_settings_are_refused` verify the fault injector in the mock systems. They are test tooling checks: the load test numbers are only meaningful if the injected failure rates are what they claim to be. `Backoff.Nearest_rank_percentiles` and `Backoff.Empty_input_has_no_percentile` verify the percentile maths used for the dashboard and the load test report.
