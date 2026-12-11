using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Humans.Analyzers.Internal;
using Humans.Base.Attributes;
using Humans.Base.Authorization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Humans.Analyzers;

/// <summary>
/// HUM0049-HUM0054: the caller-context rules (design-rules.md, <i>Authorization</i>). Edge code (controllers, view
/// components, views, MCP tools) never hands a service the actor and never calls an internal contract; services never
/// inject <c>IAuthorizationService</c>; only the listed off-request runners may enter a system caller scope, and only
/// the listed readers may ask what another person holds.
/// </summary>
/// <remarks>
/// Code not yet migrated is listed in the project's <c>CallerBaseline.txt</c>, one <c>HUMxxxx key</c> per line. The
/// list only shrinks: a line that no longer matches anything is HUM0053. A call site is keyed by its edge type and the
/// method it calls, so one line covers every call between the two.
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class CallerContextAnalyzer : DiagnosticAnalyzer
{
    public const string ActorParameterId = "HUM0049";
    public const string InternalContractId = "HUM0050";
    public const string AuthorizationServiceId = "HUM0051";
    public const string SystemCallerId = "HUM0052";
    public const string StaleBaselineId = "HUM0053";
    public const string PermissionLookupId = "HUM0054";

    public const string BaselineFileName = "CallerBaseline.txt";

    private static readonly string InternalContractAttributeFullName = typeof(InternalContractAttribute).FullName;
    private static readonly string SystemCallerScopeFullName = typeof(ISystemCallerScope).FullName;

    private const string FanoutFullName = "Humans.Base.Interfaces.IFanout";
    private const string ApplicationServiceFullName = "Humans.Base.Interfaces.IApplicationService";
    private const string OrchestratorFullName = "Humans.Base.Interfaces.IOrchestrator";
    private const string AuthorizationServiceFullName = "Microsoft.AspNetCore.Authorization.IAuthorizationService";
    private const string ClaimsPrincipalFullName = "System.Security.Claims.ClaimsPrincipal";
    private const string PolledGaugeFullName = "Humans.Base.Hosting.PolledGaugeService";
    private const string PermissionLookupFullName = "Humans.Permissions.Contracts.IPermissionLookup";

    private static readonly string[] EdgeBaseTypes =
    [
        "Microsoft.AspNetCore.Mvc.ControllerBase",
        "Microsoft.AspNetCore.Mvc.ViewComponent",
        "Microsoft.AspNetCore.Mvc.Razor.RazorPageBase",
    ];

    private const string McpToolTypeAttribute = "McpServerToolTypeAttribute";

    /// <summary>The off-request runners that run as a named system caller. Adding one needs review.</summary>
    private static readonly ImmutableHashSet<string> SystemCallerAllowList = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Humans.Cron.Services.CronRunner",
        "Humans.Cron.Services.CronScheduler",
        "Humans.Finance.Services.PleoBookingRunner",
        "Humans.Finance.Services.SepaBookingRunner",
        "Humans.Store.Controllers.StoreStripeWebhookController",
        "Humans.BoxOffice.Controllers.BoxOfficeStripeWebhookController",
        "Humans.HiEvents.Controllers.HiEventsWebhookController",
        "Humans.Pretix.Controllers.PretixWebhookController",
        "Humans.Web.Middleware.HealthCheckCallerMiddleware",
        PolledGaugeFullName);

    /// <summary>The types that read what another person holds. Adding one needs review.</summary>
    private static readonly ImmutableHashSet<string> PermissionLookupAllowList = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Humans.Permissions.Authorization.PermissionHandler",
        "Humans.Backdoor.Services.BackdoorApiKeyService",
        // A signup auto-confirms on the volunteer's own approval right, whoever enrols them.
        "Humans.Shifts.Services.ShiftSignupService");

    private static readonly string[] ActorPrefixes =
        ["actor", "viewer", "caller", "signedin", "admin", "requester", "reviewer", "approver"];

    public static readonly DiagnosticDescriptor ActorParameterRule = new(
        id: ActorParameterId,
        title: "Edge code hands a service the actor",
        messageFormat: "'{0}' passes the actor to '{1}' ({2}); the service reads the caller from ICurrentUserContext",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description:
            "An edge-facing method never takes an actor: an acting user's id or a ClaimsPrincipal. It reads the caller " +
            "itself, so the Backdoor API and MCP tools cannot skip the check.");

    public static readonly DiagnosticDescriptor InternalContractRule = new(
        id: InternalContractId,
        title: "Edge code calls an internal contract",
        messageFormat: "'{0}' calls '{1}', an internal contract; call the edge-facing method that returns the caller's view",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Internal contracts trust the calling section to have checked. Edge code has not.");

    public static readonly DiagnosticDescriptor AuthorizationServiceRule = new(
        id: AuthorizationServiceId,
        title: "Service injects IAuthorizationService",
        messageFormat: "'{0}' injects IAuthorizationService; check with IPermissionService and the caller context",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Handlers may call services, never the reverse: that loop crashed DI validation twice.");

    public static readonly DiagnosticDescriptor SystemCallerRule = new(
        id: SystemCallerId,
        title: "ISystemCallerScope outside the off-request runners",
        messageFormat: "'{0}' takes ISystemCallerScope; only the listed off-request runners may run as the system",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The allow-list in CallerContextAnalyzer is the guard on running as the system.");

    public static readonly DiagnosticDescriptor PermissionLookupRule = new(
        id: PermissionLookupId,
        title: "IPermissionLookup outside its allow-list",
        messageFormat: "'{0}' takes IPermissionLookup; check the caller with IPermissionService",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "What another person holds is a read for the admin overview and API keys, never a way to check the caller.");

    public static readonly DiagnosticDescriptor StaleBaselineRule = new(
        id: StaleBaselineId,
        title: "CallerBaseline.txt lists debt that is gone",
        messageFormat: "'{0}' no longer breaks the caller-context rules; delete its line from CallerBaseline.txt",
        category: AnalyzerCategories.Architecture,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "The caller-context baseline only shrinks.",
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        [ActorParameterRule, InternalContractRule, AuthorizationServiceRule, SystemCallerRule, PermissionLookupRule, StaleBaselineRule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        var baselineFile = context.Options.AdditionalFiles.FirstOrDefault(f =>
            string.Equals(Path.GetFileName(f.Path), BaselineFileName, StringComparison.Ordinal));
        var baseline = ReadBaseline(baselineFile?.GetText(context.CancellationToken));
        var used = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        void Report(Action<Diagnostic> report, DiagnosticDescriptor rule, string key, Location location, params object[] args)
        {
            var line = rule.Id + " " + key;
            if (baseline.ContainsKey(line))
            {
                used.TryAdd(line, 0);
                return;
            }

            report(Diagnostic.Create(rule, location, args));
        }

        context.RegisterOperationAction(
            ctx => AnalyzeInvocation(ctx, (rule, key, location, args) => Report(ctx.ReportDiagnostic, rule, key, location, args)),
            OperationKind.Invocation);

        context.RegisterSymbolAction(
            ctx => AnalyzeType(ctx, (rule, key, location, args) => Report(ctx.ReportDiagnostic, rule, key, location, args)),
            SymbolKind.NamedType);

        if (baselineFile is null)
            return;

        context.RegisterCompilationEndAction(ctx =>
        {
            foreach (var entry in baseline.Where(e => !used.ContainsKey(e.Key)))
            {
                var location = Location.Create(baselineFile.Path, entry.Value.Span, entry.Value.Lines);
                ctx.ReportDiagnostic(Diagnostic.Create(StaleBaselineRule, location, entry.Key));
            }
        });
    }

    private delegate void Reporter(DiagnosticDescriptor rule, string key, Location location, object[] args);

    private static void AnalyzeInvocation(OperationAnalysisContext context, Reporter report)
    {
        var caller = context.ContainingSymbol.ContainingTopLevelType() ?? context.ContainingSymbol as INamedTypeSymbol;
        if (caller is null || !IsEdge(caller))
            return;

        var location = context.Operation.Syntax.GetLocation();
        if (context.IsGeneratedCode && !location.GetMappedLineSpan().HasMappedPath)
            return;

        var method = ((IInvocationOperation)context.Operation).TargetMethod.OriginalDefinition;
        var target = method.ContainingType;
        if (target is null || !IsService(target))
            return;

        var callee = target.Name + "." + method.Name;
        var key = caller.ToDisplayString() + ": " + callee;

        var actor = method.Parameters.FirstOrDefault(IsActor);
        if (actor is not null)
            report(ActorParameterRule, key, location, [caller.ToDisplayString(), callee, actor.Name]);

        if (IsInternalContract(method))
            report(InternalContractRule, key, location, [caller.ToDisplayString(), callee]);
    }

    private static void AnalyzeType(SymbolAnalysisContext context, Reporter report)
    {
        var type = (INamedTypeSymbol)context.Symbol;
        if (type.TypeKind != TypeKind.Class || type.IsImplicitlyDeclared)
            return;

        var parameters = type.GetMembers().OfType<IMethodSymbol>()
            .SelectMany(m => m.Parameters)
            .ToList();

        if (Implements(type, ApplicationServiceFullName) || Implements(type, OrchestratorFullName))
        {
            var injected = parameters.FirstOrDefault(p => IsType(p.Type, AuthorizationServiceFullName));
            if (injected is not null)
                report(AuthorizationServiceRule, type.ToDisplayString(), injected.Locations[0], [type.ToDisplayString()]);
        }

        var scope = parameters.FirstOrDefault(p => IsType(p.Type, SystemCallerScopeFullName));
        if (scope is not null && !Implements(type, SystemCallerScopeFullName) && !IsAllowedSystemCaller(type))
            report(SystemCallerRule, type.ToDisplayString(), scope.Locations[0], [type.ToDisplayString()]);

        var lookup = parameters.FirstOrDefault(p => IsType(p.Type, PermissionLookupFullName));
        if (lookup is not null && !Implements(type, PermissionLookupFullName)
            && !PermissionLookupAllowList.Contains(type.ToDisplayString()))
            report(PermissionLookupRule, type.ToDisplayString(), lookup.Locations[0], [type.ToDisplayString()]);
    }

    private static bool IsEdge(INamedTypeSymbol type) =>
        EdgeBaseTypes.Any(type.InheritsFromOrEquals)
        || type.GetAttributes().Any(a => string.Equals(a.AttributeClass?.Name, McpToolTypeAttribute, StringComparison.Ordinal));

    /// <summary>An interface from Humans, or a concrete service or orchestrator injected directly.</summary>
    private static bool IsService(INamedTypeSymbol type) =>
        type.TypeKind == TypeKind.Interface
            ? type.ContainingNamespace?.ToDisplayString().StartsWith("Humans", StringComparison.Ordinal) == true
            : Implements(type, ApplicationServiceFullName) || Implements(type, OrchestratorFullName);

    private static bool IsActor(IParameterSymbol parameter)
    {
        if (IsType(parameter.Type, ClaimsPrincipalFullName))
            return true;

        var type = parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : parameter.Type;
        if (!IsType(type, "System.Guid"))
            return false;

        var name = parameter.Name.ToLowerInvariant();
        return string.Equals(name, "currentuserid", StringComparison.Ordinal)
            || name.EndsWith("byuserid", StringComparison.Ordinal)
            || ActorPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal));
    }

    private static bool IsInternalContract(IMethodSymbol method)
    {
        if (HasInternalMark(method))
            return true;

        var type = method.ContainingType;
        if (type.TypeKind == TypeKind.Interface)
            return IsInternalInterface(type);

        return type.AllInterfaces.Any(i => IsInternalInterface(i) && i.GetMembers(method.Name).Any(m =>
            SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(m), method)));
    }

    /// <summary>The interface that declares the method decides, not one it happens to share a class with.</summary>
    private static bool IsInternalInterface(INamedTypeSymbol type) =>
        HasInternalMark(type) || IsType(type, FanoutFullName) || type.Interfaces.Any(i => IsType(i, FanoutFullName));

    private static bool HasInternalMark(ISymbol symbol) =>
        symbol.GetAttributes().Any(a => IsType(a.AttributeClass, InternalContractAttributeFullName));

    private static bool IsAllowedSystemCaller(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SystemCallerAllowList.Contains(current.ToDisplayString()))
                return true;
        }

        return false;
    }

    private static bool Implements(INamedTypeSymbol type, string fullName) =>
        type.AllInterfaces.Any(i => IsType(i, fullName));

    private static bool IsType(ITypeSymbol? type, string fullName) =>
        type is not null && string.Equals(type.ToDisplayString(), fullName, StringComparison.Ordinal);

    private static Dictionary<string, (TextSpan Span, LinePositionSpan Lines)> ReadBaseline(SourceText? text)
    {
        var entries = new Dictionary<string, (TextSpan, LinePositionSpan)>(StringComparer.Ordinal);
        if (text is null)
            return entries;

        foreach (var line in text.Lines)
        {
            var value = line.ToString().Trim();
            if (value.Length > 0 && value[0] != '#')
                entries[value] = (line.Span, text.Lines.GetLinePositionSpan(line.Span));
        }

        return entries;
    }
}
