<!-- freshness:triggers
  src/Sections/Humans.Guide/**
  src/Humans.Base/Services/GitHubGuideContentSource.cs
  src/Humans.Base/Configuration/GuideSettings.cs
  docs/guide/**
-->
<!-- freshness:flag-on-change
  Guide rendering pipeline, role-filtering rules, refresh route, or anonymous-access policy may have shifted.
-->

# 39 — In-App Guide

Humans read the handbook inside the app and follow its links to the relevant pages. Authors maintain the handbook through GitHub review. [Guide.md](../Guide.md) owns content sources, caching, role filtering, rendering, localization and access rules.

## User Stories

- As a signed-in human, I open Guide from the user menu to understand the parts of the app I use and follow links to them.
- As a signed-out visitor, I open a public Guide link and read the handbook content available without an account.
- As a team coordinator, I read guidance for managing my team alongside the general handbook.
- As a camp lead, I read the camp-lead guidance appropriate to my responsibility.
- As a domain admin, I read the relevant administration guidance; Board and Admin can read the complete handbook.
- As an Admin, I refresh Guide after a handbook change is merged, then see whether any pages failed to refresh.

## Authoring

Guide pages are authored under `docs/guide/` through pull requests. There is no in-app editor. The current content-source and refresh contracts are documented once in [Guide.md](../Guide.md).
