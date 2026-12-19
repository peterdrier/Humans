using JetBrains.Annotations;

namespace Humans.Base.Models;

// JSON row shape for a person-search endpoint. In Humans.Base rather than Shell because
// Humans.Users' profile API returns it and a section cannot reference Humans.Web; it names
// no section vocabulary, which is the test.

[UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.WithMembers)]
public record BurnerNameCountResult(int Count);
