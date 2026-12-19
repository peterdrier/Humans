using Humans.Base.Configuration;

namespace Humans.Finance;

internal static class SepaCredentials
{
    internal static readonly CredentialSetup CreditorIban = new()
    {
        Name = "IBAN the SEPA payouts leave from",
        CreateAt = "Not a vendor key: the IBAN of the association's bank account, from the bank's account details.",
        PermissionsNote = "Nothing to pick. Masked here because it is an account number.",
        Steps =
        [
            "Copy the IBAN of the account that pays reimbursements.",
            "Set one of the two variables. `SEPA_CREDITOR_IBAN` wins when both are set.",
        ],
        Environments = "Production. Without the `Sepa__*` settings `/Finance/Creditors` says payout is unavailable.",
        Verify = "`/Finance/Creditors` offers the payout file once the SEPA settings are complete.",
    };
}
