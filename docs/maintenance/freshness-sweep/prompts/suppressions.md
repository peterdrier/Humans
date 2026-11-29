Read the suppressions in Directory.Build.props at repo root (its <NoWarn> property and any
per-rule <Rule Id=...> elements), tests/Directory.Build.props (say "test projects only"), and
every `dotnet_diagnostic.<RULE_ID>.severity = none` line in .editorconfig (say "via
`.editorconfig`", and name the path section when the line is scoped to one). List each
suppression as `- \`<RULE_ID>\` - <one-line description>`. Use Roslyn analyzer documentation
knowledge to fill the description (e.g., MA0048 = "File name must match type name"). If a rule
ID is unknown, write "TBD: look up rule description".
