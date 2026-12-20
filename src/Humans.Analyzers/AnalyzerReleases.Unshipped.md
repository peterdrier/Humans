### New Rules

Rule ID | Category              | Severity | Notes
--------|-----------------------|----------|----------------------------------------------------------------------
HUM0001 | Humans.Architecture   | Error    | Reference to deleted email-identity-decoupling legacy member
HUM0002 | Humans.Architecture   | Error    | Write to Identity-derived User column from Application or Web
HUM0003 | Humans.Architecture   | Error    | UserManager.FindByEmailAsync / FindByNameAsync called from Application or Web
HUM0005 | Humans.Architecture   | Error    | IUserEmailService.UpdateEmailAsync called from outside AccountController
HUM0006 | Humans.Architecture   | Error    | IUserRepository.ApplyUserEmailReconcilePlanAsync called from outside approved user-email services
HUM0007 | Humans.Architecture   | Error    | Concurrency token metadata is forbidden in live source
HUM0008 | Humans.Architecture   | Error    | Controller constructor injects an application DbContext
HUM0009 | Humans.Architecture   | Error    | Class uses an application DbContext but does not implement IRepository
HUM0010 | Humans.Architecture   | Warning  | Reference to symbol decorated with [ExpiresOn(date)] (escalates to Error on/after the date)
HUM0011 | Humans.Architecture   | Warning  | Declaration decorated with [ExpiresOn(date)] is past its date (escalates to Error after the graceDays window)
HUM0014 | Humans.Architecture   | Error    | Controller injects a repository directly (must go through the section application service)
HUM0015 | Humans.Architecture   | Error    | Type decorated with [SurfaceBudget(N)] declares more than N public-instance methods
HUM0016 | Humans.Architecture   | Error    | Type decorated with [SurfaceBudget(N)] declares fewer than N public-instance methods (slack — decrement budget)
HUM0019 | Humans.Architecture   | Warning  | Read of Identity-derived User column (Email/NormalizedEmail/UserName/NormalizedUserName) from Application or Web
HUM0020 | Humans.Architecture   | Error    | Caching decorator references a repository directly instead of routing through the keyed inner service
HUM0025 | Humans.Architecture   | Error    | A DbSet table is referenced (read or written) by more than one repository — a table must belong to exactly one repository
HUM0026 | Humans.Architecture   | Error    | IOrchestrator implementer injects an I*Repository, an application DbContext, or IDbContextFactory<TContext> parameterized on one
HUM0027 | Humans.Architecture   | Error    | Type implements both IApplicationService and IOrchestrator — the role axis is exclusive
HUM0028 | Humans.Architecture   | Error    | Interface extends IInvalidator
HUM0030 | Humans.Architecture   | Error    | Date/time format-string literal used outside the single sanctioned home (Humans.Base.Extensions.DateFormattingExtensions) — custom .ToString format, interpolation format clause, or NodaTime *Pattern.Create literal
HUM0031 | Humans.Architecture   | Error    | Controller method exceeds the business-logic thresholds (statements > 40 or cyclomatic complexity > 15) — move the logic into the section's application service
HUM0034 | Humans.Architecture   | Error    | Public type in a section outside Contracts/ that is not the Section entry point, the <Section>Resource marker, an EF migration, or a framework-required-public type (view component, tag helper); a public I*Management interface anywhere, Contracts/ and .Contracts leaves included
HUM0035 | Humans.Architecture   | Error    | Repository interface or implementation declared under a section Contracts/ folder
HUM0033 | Humans.Architecture   | Error    | State-changing controller action ([HttpPost]/[HttpPut]/[HttpDelete]/[HttpPatch]) passes a request-scoped cancellation token (HttpContext.RequestAborted or the action's own CancellationToken parameter) to a method marked [ExternalWrite]
HUM0036 | Humans.Architecture   | Error    | View component invoked by its string name (IViewComponentHelper.InvokeAsync(string, …), the InvokeAsync(helper, string) extension, Controller.ViewComponent(string, …), ViewComponentResult.ViewComponentName) — invoke it by Type; analyzes Razor-generated code, skipping unmapped <vc:> tag-helper internals
HUM0037 | Humans.Architecture   | Error    | EF infrastructure or IQueryable used in a Contracts folder or .Contracts leaf; Identity user models remain allowed
HUM0038 | Humans.Architecture   | Error    | Read path writes: a controller action answering GET ([HttpGet]/[HttpHead], or no verb attribute) or a view component Invoke/InvokeAsync calls a member of an I*Write interface or a method marked [ExternalWrite]
HUM0039 | Humans.Architecture   | Error    | The User or UserEmail EF entity is named outside Humans.Base and the Users section
HUM0041 | Humans.Architecture   | Error    | A view writes UserInfo.BurnerName as plain text instead of rendering the person with <vc:human>; analyzes Razor-generated code mapped to a .cshtml line
HUM0042 | Humans.Naming         | Error    | Method name has more than six words (not counting Async) or contains "And"; overrides, interface implementations and controller actions are exempt
HUM0043 | Humans.Naming         | Error    | Test name is not Method_Result / Method_Condition_Result: a lowercase sentence, more than three parts, more than ten words, or "And" after the first part
HUM0044 | Humans.Naming         | Error    | NameBaseline.txt lists a method that is gone or no longer breaks HUM0042/HUM0043
HUM0045 | Humans.Architecture   | Error    | string.Format over a localized string (LocalizedString or its .Value) — pass the arguments to the localizer indexer, localizer[key, args]; analyzes Razor-generated code mapped to a .cshtml line
HUM0046 | Humans.Structure      | Error    | A hand-written type is declared in more than one non-generated file — partial is for generated code only
HUM0047 | Humans.Architecture   | Error    | A view writes a decimal, double, float or date into an HTML attribute without formatting it, so it renders in the member's culture; analyzes Razor-generated code mapped to a .cshtml line
HUM0048 | Humans.Architecture   | Error    | A field, property, parameter or return type is DateTime, DateTimeOffset, DateOnly or TimeOnly — use NodaTime; locals, implementations of library members outside Humans, and expression-bodied members converting to or from NodaTime are allowed
HUM0049 | Humans.Architecture   | Error    | Edge code (controller, view component, view, MCP tool) passes an actor (an actor-named Guid or a ClaimsPrincipal) to a service; CallerBaseline.txt lists the debt
HUM0050 | Humans.Architecture   | Error    | Edge code calls an internal contract ([InternalContract] or an IFanout interface); CallerBaseline.txt lists the debt
HUM0051 | Humans.Architecture   | Error    | An IApplicationService or IOrchestrator injects IAuthorizationService; CallerBaseline.txt lists the debt
HUM0052 | Humans.Architecture   | Error    | ISystemCallerScope taken by a type outside the off-request runner allow-list
HUM0053 | Humans.Architecture   | Error    | CallerBaseline.txt lists debt that is gone
HUM0054 | Humans.Architecture   | Error    | IPermissionLookup taken by a type outside its allow-list; CallerBaseline.txt lists the debt
HUM0055 | Humans.Architecture   | Error    | A view uses a Bootstrap Icons class (bi bi-*); only Font Awesome 7 is loaded, so it renders nothing; reads the .cshtml text
HUM0056 | Humans.Architecture   | Error    | A view calls Markdig.Markdown.ToHtml or constructs HtmlSanitizer instead of @Html.SanitizedMarkdown(...); analyzes Razor-generated code mapped to a .cshtml line
HUM0057 | Humans.Architecture   | Error    | <, >, <= or >= on an enum inside a lambda converted to an expression tree; enums are stored as strings, so SQL compares names, not order
HUM0058 | Humans.ScreenRules     | Warning  | Screen rule R76: hand-picked styling in a view (style=, fs-*, fa-2x+, display-* off a heading, hard colours, hex in a view's CSS); reads the .cshtml text
HUM0059 | Humans.ScreenRules     | Warning  | Screen rule R59: raw coloured Bootstrap badge instead of <status-badge>, an amber or red count that asks for action excepted; reads the .cshtml text
HUM0060 | Humans.ScreenRules     | Warning  | Screen rule R53: hand-written <table> instead of _Table, nested, rowspan and marked tables excepted; reads the .cshtml text
HUM0061 | Humans.ScreenRules     | Warning  | Screen rule R11: bare <h1> instead of <page-header> or <page-hero>, or a second <page-header> in one view; reads the .cshtml text
HUM0062 | Humans.ScreenRules     | Warning  | Screen rule R19: hand-rolled breadcrumb outside the Breadcrumb component; reads the .cshtml text
HUM0063 | Humans.ScreenRules     | Warning  | Screen rule R35: field marked by an asterisk alone; reads the .cshtml text
HUM0064 | Humans.ScreenRules     | Warning  | Screen rule R45: alert with no role; reads the .cshtml text
HUM0065 | Humans.ScreenRules     | Warning  | Screen rule R47: TableModel.For(...) builder with no .Empty(...); Razor-generated code mapped to a .cshtml line
HUM0066 | Humans.ScreenRules     | Warning  | Screen rule R49: data-confirm on a control inside a form that has its own (never asked); reads the .cshtml text
HUM0067 | Humans.ScreenRules     | Warning  | Screen rule R69: "successfully", "please", "oops" or "sorry" in neutral resx text
HUM0068 | Humans.ScreenRules     | Warning  | Screen rule R72: number formatted with the currency specifier ("C") instead of ToEuro()
HUM0069 | Humans.ScreenRules     | Warning  | Screen rule R82: <img> with no alt, or a button with only an icon and no accessible name; reads the .cshtml text
HUM0070 | Humans.ScreenRules     | Warning  | Screen rule R86: inline event handler attribute; reads the .cshtml text
HUM0071 | Humans.ScreenRules     | Warning  | Screen rule R87: boolean attribute given a string that renders it either way; Razor-generated code mapped to a .cshtml line
HUM0072 | Humans.Architecture   | Error    | TempData written with the SuccessMessage/ErrorMessage/InfoMessage key outside HumansControllerBase; use SetSuccess/SetError/SetInfo
HUM0073 | Humans.Structure      | Error    | A namespace has a segment named System below its root, which shadows the BCL System namespace for its siblings
HUM0074 | Humans.Architecture   | Error    | In a HumansControllerBase controller, the nullable GetCurrentUserId() is read outside an [AllowAnonymous] action; read CurrentUserId
HUM0075 | Humans.Architecture   | Error    | A declared permission key is not <Noun>.<Verb> with the verb View, Manage or Admin
