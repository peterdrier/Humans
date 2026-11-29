<!-- freshness:triggers
  src/Humans.Base/Interfaces/ISection.cs
  src/Humans.Web/Extensions/SectionActivation.cs
  src/Humans.Web/Extensions/SectionDiscoveryExtensions.cs
  src/Humans.Web/Hosting/SectionControllerFeatureProvider.cs
  src/Humans.Web/Hosting/SectionViewComponentFeatureProvider.cs
-->
<!-- freshness:flag-on-change
  What startup validates and which sections Shell itself pins — review whenever activation, discovery, or a Shell-to-section reference changes. Describe the pinned set qualitatively; never write its count (memory/process/no-derived-aggregates-in-docs.md).
-->

# Section Activation

## Business Context

Every section assembly ships in every build. Whether a deployment runs one is
`ISection.IsActive`, which **defaults to true** (nobodies-collective/Humans#1081) — a
section opts itself out by overriding it, and nothing else has to know.

There is deliberately no configuration key and no name list. A list of section names is a
string that can be misspelled, and a misspelling would silently drop a working section; a
property on the interface cannot be. No section name is written down in Shell either — the
dependency graph is derived from real assembly references, so a new section is covered the
moment it ships an `ISection` entry point.

```csharp
public sealed class Section : SectionBase
{
    public override bool IsActive => false;   // this deployment does not run Cantina

    public override void Register(IServiceCollection services, IConfiguration configuration) { … }
}
```

## What startup checks

Deactivating a section that something running consumes is reported, never refused
([`no-startup-guards`](../../../memory/architecture/no-startup-guards.md)): boot logs each
breach at `Error` and `/Debug/Sections` shows it. The app still boots; the deactivated
section's routes 404 and whatever injects its services fails at that request. A breach is
one of:

- **An active section's dependency is deactivated.** A section reaches another only through
  that section's `.Contracts` assembly, so a referenced `Humans.X.Contracts` maps back to
  section `X`; the graph is those edges. Transitivity needs no extra pass — every active
  section is checked, so a chain breaks at whichever link is missing.
- **A section Shell itself consumes is deactivated.** Shell always runs — `HomeController`
  names `IUserService` — so its own references are checked as if it were an active
  section. It appears in the logged breach under its assembly name, `Web`.

### What the scan cannot see

Only references the compiler emits. A section named as a *string* — an
`asp-controller="X"` link in a Razor view — produces no assembly reference, so no
reference-based scan can find it. (`Component.InvokeAsync("Y")` was the other shape; HUM0036
now fails the build on it, so view components are always a compiled `Type` reference.)

nobodies-collective/Humans#1090 found two shapes of this and closed them:

- **Shell to section.** `_Layout.cshtml` used to link `Search` and `Tour` that way. Both
  are now `ISectionNav` contributions (`Humans.Search/Section.cs`,
  `Humans.Tour/Section.cs`), so the top nav no longer names either, and Tour's dashboard
  card is its own contribution (`TourCardViewComponent`, via `ISectionMemberDashboard`), so
  deactivating Tour simply drops the card.
- **Section to section.** `Humans.Users` renders `<vc:user-parts>` and `Humans.Camps` renders
  `<vc:camp-parts>`; each invokes whatever the active sections contribute through `IUserPart`
  / `ICampPart` (Events contributes `EventsCard` to both from its `Section.cs`), by `Type`.
  Neither Users nor Camps holds a reference to Events, so deactivating Events simply drops
  the card. (`Humans.Events` references `Humans.Camps` because `EventsController` derives from
  `HumansCampControllerBase`; the contribution seam is what keeps that edge one-directional.)

Shell still pins a large minority of the shipped sections, and those plus the transitive
closure of what they consume cannot be deactivated without breaking requests — which leaves activation useful mainly
for the sections Shell does not name. How big that pinned set is measures the epic's debt,
not a design target: each seam lane (nobodies-collective/Humans#1073 and its lanes) removes
Shell references by moving nav, tiles, chrome and policies behind `ISectionContribution`
seams, and the pinned set shrinks with it. `SectionActivation.ShellDependencies` is what
actually computes the set — read it there rather than trusting a number written down here.

## What a deactivated section contributes

Nothing. Composition reads `SectionDiscoveryExtensions.ActiveSectionAssemblies()`
throughout, so a deactivated section has no `Register` call, no DI registrations, no
controllers, no view components, no recurring jobs, no authorization policies, no health
checks, no endpoints, no nav or tile entries, and no resource types. Its `DbContext` is
never registered, so it never migrates.

Controllers and view components need explicit removal rather than mere omission: MVC's
default feature providers walk every application part and would otherwise keep a
deactivated section's *public* controllers routable and its *public* view components
resolvable, failing at request time on services nobody registered.
`SectionControllerFeatureProvider` and `SectionViewComponentFeatureProvider` drop them.

The active set is resolved once per process and cached. That is safe here where a config
key would not have been: `IsActive` is a property of the shipped code, so every host in a
process — every `WebApplicationFactory` in the integration suite builds one — resolves the
same set.

## Diagnosing

Startup logs both sets at `Information`:

```
Sections: 39 active of 42 discovered. Active: Agent, Auth, …. Inactive: Cantina, Guide, Tour
```

That line is the first thing to read when a section's page 404s — a deactivated section is
indistinguishable from a missing one at the URL, where the old by-name registration would
have been a compile error. See
[`section-controllers-need-feature-provider`](../../../memory/architecture/section-controllers-need-feature-provider.md).
