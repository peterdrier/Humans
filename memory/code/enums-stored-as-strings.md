---
name: Enums are stored as strings
description: "Mapping an enum property in an EF configuration: always `HasConversion<string>()` with a max length, never `HasConversion<int>()` or the int default."
---

Every enum column is stored as its member name: `b.Property(x => x.Status).HasConversion<string>().HasMaxLength(50);`. EF's default (no conversion) and `HasConversion<int>()` both store a number, and neither is allowed.

**Why:** a stored number means whatever member sits at that position today: reordering or inserting a member silently changes old rows, and raw rows are unreadable. Peter, 2026-12-04: "Enum should always go in as strings."

**How to apply:** set the conversion when you add the property. Ordering comparisons on these columns are a build error (HUM0057). An existing int enum column moves by adding a nullable string twin, dual-writing it, backfilling it through a repair screen (never a migration, see [[no-data-backfills]]), switching reads, then dropping the int column with Peter's OK per drop ([[destructive-drops-need-approval]]).

**Debt:** as of 2026-12-04 only Store's `store_orders.State` and `store_payments.Method` are int, both mid-move under peterdrier/Humans#1925.
