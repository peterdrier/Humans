using Humans.Holded.Contracts;

namespace Humans.Finance.Services;

internal enum CashActivity
{
    Operating,
    InterestPaid,
    InterestReceived,
    Dividends,
    IncomeTax,
    Investing,
    Financing,
    Exchange,
    Unclassified,
}

internal static class StatementCash
{
    internal static bool IsCash(int account) => account is >= 57_000_000 and < 57_700_000;

    internal static IReadOnlyList<(CashActivity Activity, decimal Amount)> Classify(
        IReadOnlyList<HoldedLedgerLineInfo> lines)
    {
        var cash = lines.Where(l => IsCash(l.AccountNum) && (l.Debit != 0m || l.Credit != 0m)).ToList();
        if (cash.Count == 0)
        {
            return [];
        }

        var net = cash.Sum(l => l.Debit - l.Credit);
        if (lines.Sum(l => l.Debit - l.Credit) != 0m || lines.Any(l => l.Debit != 0m && l.Credit != 0m))
        {
            return [(CashActivity.Unclassified, net)];
        }

        var postings = lines.Where(l => !IsCash(l.AccountNum) && l.Debit != l.Credit)
            .Select(l => (Account: l.AccountNum, Amount: l.Credit - l.Debit))
            .ToList();
        RemoveDepreciation(postings);
        if (postings.Count == 0)
        {
            return [];
        }

        var mixedCash = cash.Any(l => l.Debit > l.Credit) && cash.Any(l => l.Debit < l.Credit);
        if (postings.All(p => IsExchange(p.Account)))
        {
            // The same exchange accounts also record gains and losses on receivables and debt.
            var foreignCash = cash.Any(l => l.AccountNum / 100_000 is 571 or 573 or 575);
            var accounts = cash.Select(l => l.AccountNum).Distinct().Count();
            return foreignCash && (accounts == 1 && !mixedCash || accounts == 2 && mixedCash) &&
                net != 0m && postings.All(p => Math.Sign(p.Amount) == Math.Sign(net))
                ? [(CashActivity.Exchange, net)]
                : [(CashActivity.Unclassified, net)];
        }

        if (mixedCash || net == 0m)
        {
            return [(CashActivity.Unclassified, net)];
        }

        if (IsFixedAssetTransaction(postings, net))
        {
            return [(CashActivity.Investing, net)];
        }

        var cashSign = Math.Sign(net);
        if (postings.Any(p => p.Account / 100_000 == 441) && postings.All(p => (p.Account / 100_000) switch
            {
                441 => Math.Sign(p.Amount) == cashSign,
                626 => Math.Sign(p.Amount) != cashSign,
                _ => false,
            }))
        {
            return [(CashActivity.Operating, net)];
        }

        var counterpart = postings.Where(p => !IsExchange(p.Account)).ToList();
        if (counterpart.Count != postings.Count)
        {
            // In a foreign trade settlement the booked exchange difference is part of the actual payment.
            var counterpartSign = Math.Sign(counterpart.Sum(p => p.Amount));
            return counterpartSign == Math.Sign(net) && counterpart.All(p =>
                p.Account / 1_000_000 is >= 40 and <= 44 &&
                ActivityOf(p.Account) == CashActivity.Operating && Math.Sign(p.Amount) == counterpartSign)
                ? [(CashActivity.Operating, net)]
                : [(CashActivity.Unclassified, net)];
        }

        if (postings.Any(p => Math.Sign(p.Amount) != cashSign ||
                              ActivityOf(p.Account) == CashActivity.Unclassified))
        {
            return [(CashActivity.Unclassified, net)];
        }

        return postings.GroupBy(p => ActivityOf(p.Account))
            .Select(g => (g.Key, g.Sum(p => p.Amount)))
            .ToList();
    }

    private static void RemoveDepreciation(List<(int Account, decimal Amount)> postings)
    {
        for (var asset = 0; asset < 3; asset++)
        {
            var expense = 680 + asset;
            var accumulated = 280 + asset;
            var expenseTotal = postings.Where(p => p.Account / 100_000 == expense).Sum(p => p.Amount);
            var accumulatedTotal = postings.Where(p => p.Account / 100_000 == accumulated).Sum(p => p.Amount);
            if (expenseTotal != 0m && expenseTotal == -accumulatedTotal)
            {
                postings.RemoveAll(p => p.Account / 100_000 == expense || p.Account / 100_000 == accumulated);
            }
        }
    }

    private static bool IsFixedAssetTransaction(List<(int Account, decimal Amount)> postings, decimal net)
    {
        var assetLines = postings.Where(p => p.Account / 1_000_000 is >= 20 and <= 23).ToList();
        if (assetLines.Count == 0)
        {
            return false;
        }

        var cashSign = Math.Sign(net);
        if (assetLines.Any(p => Math.Sign(p.Amount) != cashSign))
        {
            return false;
        }

        return postings.All(p => (p.Account / 100_000) switch
        {
            >= 200 and <= 239 => true,
            // VAT belongs to the underlying acquisition or sale when booked in that journal.
            472 or 477 => Math.Sign(p.Amount) == cashSign,
            // Partial settlements and disposals can include a noncash offset.
            161 or 173 or 511 or 523 or 253 or 543 or >= 280 and <= 282 or >= 290 and <= 292
                or >= 670 and <= 672 => Math.Sign(p.Amount) != cashSign,
            >= 770 and <= 772 => Math.Sign(p.Amount) == cashSign,
            _ => false,
        });
    }

    private static bool IsExchange(int account) => account / 100_000 is 668 or 768;

    private static CashActivity ActivityOf(int account)
    {
        var prefix = account / 100_000;
        var subaccount = account / 10_000;
        return prefix switch
        {
            473 => CashActivity.IncomeTax,
            470 or 475 or 630 when subaccount is 4709 or 4752 or 6300 => CashActivity.IncomeTax,
            506 or 514 or 527 or 528 or 567 or 661 or 662 or 665 => CashActivity.InterestPaid,
            533 or 534 or 546 or 547 or 568 or 761 or 762 => CashActivity.InterestReceived,
            535 or 545 or 760 => CashActivity.Dividends,
            161 or 173 or 511 or 523 or >= 200 and <= 239 or >= 240 and <= 242 or >= 250 and <= 254
                or 258 or 260 or 265 or >= 530 and <= 532 or >= 540 and <= 544 or 548 or 556
                or 565 or 566 => CashActivity.Investing,
            100 or 101 or 102 or 118 or >= 130 and <= 132 or >= 940 and <= 942
                or 150 or 160 or 162 or 163 or >= 170 and <= 172 or 174 or 177 or 179
                or 180 or 185 or 500 or 502 or 505 or 507 or 509 or 510 or 512 or 513 or 521 or 522
                or 524 or 526 or 557 or 558 or 560 or 561 or 664 => CashActivity.Financing,
            520 when subaccount is 5200 or 5201 or 5208 or 5209 => CashActivity.Financing,
            181 or >= 400 and <= 419 or >= 430 and <= 449 or 460 or 464 or 465 or 466 or 467
                or 471 or 472 or 476 or 477 or 480 or 485 or >= 600 and <= 609 or >= 620 and <= 629
                or 631 or 634 or 636 or 639 or >= 640 and <= 649 or 650 or 653 or 654 or 656 or 658
                or 659 or 669 or 678 or >= 700 and <= 709 or >= 720 and <= 723 or 728 or 740 or 747 or 748
                or >= 751 and <= 759 or 769 or 778 => CashActivity.Operating,
            470 or 475 when subaccount is 4700 or 4707 or 4750 or 4751 or 4757
                => CashActivity.Operating,
            _ => CashActivity.Unclassified,
        };
    }
}
