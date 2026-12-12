# Finance — Authorization

| Controller | Scope | Roles | Source |
|---|---|---|---|
| `FinanceController` | Class | `FinanceAdmin, Board, Admin` to read; every POST `FinanceAdmin, Admin` | `FinancePolicies.Read` covers both financial statement presentations, the forecast, Holded, creditors, SEPA payouts and Pleo booking. `FinancePolicies.Manage` covers every POST ([routing table](Finance.md#routing)). |
| `PaymentDetailsAdminController` | Class | `Admin` | `PolicyNames.AdminOnly` — `POST /Finance/Admin/Members/{id}/RevealIban`. FinanceAdmin may **not** reveal a raw IBAN. |
| `PaymentDetailsViewComponent` | In-component | `Admin` | `AuthorizeAsync(User, PolicyNames.AdminOnly)` plus `ProfileCardViewMode.Admin`: its host `/Users/Admin/{id}` also admits Board and UsersAdmin, who get empty content |

The [tax comparison](features/tax-forms.md) inherits Finance Read. Its only request is a GET for a year and quarter. The accountant’s amounts have no server input or storage.
