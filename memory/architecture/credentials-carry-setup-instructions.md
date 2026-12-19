---
name: Every credential carries its setup instructions
description: "Registering a sensitive setting, or adding a call to a vendor client: the section's `CredentialSetup` lists every scope the code needs, and it shows on `/Debug/Configuration`."
---

Each external credential is registered with a `CredentialSetup` (`src/Humans.Base/Configuration/CredentialSetup.cs`): where to make it, every scope or permission with what it is for, the steps, which environments carry it, and how to check it. The section whose client uses the credential writes it (`<Vendor>Credentials.cs` beside its `Section.cs`) and passes it as `setup:` to `GetOptionalSetting`, `GetRequiredSetting` or `RegisterEnvironmentVariable`. `/Debug/Configuration` renders it with the exact environment variable name.

**Why:** Peter, 2026-12-19. Replacement Pleo and Holded keys kept shipping with scopes missing (peterdrier/Humans#3139, peterdrier/Humans#2430, peterdrier/Humans#3194): each time he was told to add the one scope that had just failed, with no list of what else the key needed, so the next call broke the next night. Vendors do not report a key's scopes, so the complete list has to live with the code that makes the calls.

**How to apply:**

- A new sensitive setting needs a `setup:`; `SectionConfigurationSeamTests` fails without one.
- A new call in a vendor client: add its scope to that section's `CredentialSetup` in the same PR. The list is derived from the calls, never from what failed last.
- A vendor fact confirmed from neither the code nor the vendor's public documentation goes in `Unverified`, or `IsVerified: false` on the permission. Never guess a scope name.
- An error for a missing scope points at `/Debug/Configuration`, not at the one scope alone.
- Never put a key's value in the instructions.

**Related:** [[section-state-visibility]], [[vendor-connectors-own-sections]], [[stripe-restricted-keys]].
