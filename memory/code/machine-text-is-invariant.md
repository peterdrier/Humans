---
name: Machine text is invariant, people text follows the member
description: "Formatting a number or date into a string, attribute, key, URL or payload, or writing a format error message: pick the culture on purpose and name the expected format."
---

`CultureInfo.CurrentCulture` follows the member's language; forms, query strings and route values bind invariant (dot decimals, `yyyy-MM-dd` dates) under every culture (peterdrier/Humans#2581).

**Rule:**
- Text a machine reads (cache and dedup keys, audit details, URLs, API payloads, HTML attribute values, `data-*`, hidden inputs) uses `CultureInfo.InvariantCulture`. MA0076 and MA0011 are warnings; HUM0047 catches raw numbers and dates in view attributes.
- Text a person reads uses the current culture, or a `DateFormattingExtensions` / currency helper.
- Integers count as culture-insensitive (`CultureInsensitiveTypes.cs`); every other number and date gets an explicit culture.
- A format error names the format with an example ("Use a dot for decimals and no thousands separator, like 1234.50."). Never just "invalid format".

**Why:** a Spanish member's comma decimal in a `type="number"` value renders empty and posts back wrong, and a vague format error leaves people guessing whether a comma or a dot is wanted.

**How to apply:** when formatting, ask "does a machine or a person read this?" When writing a validation or parse error, include the expected format and an example in all cultures.
