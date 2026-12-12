# Section Dependency Graph

Which section projects reference which, read from the `<ProjectReference>` items in
`src/Sections/*/*.csproj`. One node per section; a `Humans.<X>.Contracts` project folds
into section X.

- Solid arrow (`-->`): the section references the other section's implementation project.
- Dashed arrow (`-.->`): it references only the other section's `.Contracts` project.
- Not drawn: `Humans.Base` (every section references it) and `Humans.Web` (the Shell
  references every section).

The block below is generated. Do not edit it by hand; run
`bash docs/scripts/generate-dependency-graph.sh`.

<!-- BEGIN GENERATED: bash docs/scripts/generate-dependency-graph.sh -->

```mermaid
graph LR
    Agent
    Audit
    Auth
    Backdoor
    BoxOffice
    Budget
    Calendar
    Campaigns
    Camps
    Cantina
    CityPlanning
    Consent
    Containers
    Cron
    Debug
    Development
    Didit
    EarlyEntry
    Email
    Events
    Expenses
    Finance
    Gate
    Gdpr
    Google
    Governance
    Grants
    Guide
    HiEvents
    Holded
    Issues
    LLMs
    LowIncome
    MailerLite
    MailingList
    Monitor
    Notifications
    Onboarding
    Permissions
    Pleo
    Preapprovals
    Pretix
    Problems
    Rideshare
    Roles
    Scanner
    Search
    Settings
    Shifts
    Store
    Stripe
    Surveys
    Tasks
    Teams
    TicketTailor
    Tickets
    Tour
    Users
    Workgroups
    YoungAdult
    Agent --> Audit
    Agent --> Auth
    Agent --> Consent
    Agent --> Governance
    Agent --> Issues
    Agent --> LLMs
    Agent --> Settings
    Agent --> Shifts
    Agent -.-> Teams
    Agent -.-> Tickets
    Auth --> Email
    Auth --> Notifications
    Auth -.-> Teams
    Auth -.-> Users
    Backdoor --> Agent
    Backdoor --> Auth
    Backdoor --> Budget
    Backdoor --> Expenses
    Backdoor --> Holded
    Backdoor --> Issues
    Backdoor --> Notifications
    Backdoor --> Permissions
    Backdoor --> Store
    Backdoor --> Surveys
    Backdoor --> Tasks
    Backdoor -.-> Finance
    Backdoor -.-> Teams
    BoxOffice --> Stripe
    BoxOffice -.-> Tickets
    Budget --> Audit
    Budget --> Auth
    Budget --> Permissions
    Budget --> Settings
    Budget -.-> Camps
    Budget -.-> Finance
    Budget -.-> Teams
    Budget -.-> Tickets
    Calendar --> Audit
    Calendar -.-> Teams
    Campaigns --> Auth
    Campaigns --> Email
    Campaigns --> Notifications
    Campaigns -.-> Teams
    Campaigns -.-> Tickets
    Campaigns -.-> Users
    Camps --> Auth
    Camps --> EarlyEntry
    Camps --> Email
    Camps --> Google
    Camps --> Notifications
    Camps --> Settings
    Camps --> Shifts
    Camps -.-> CityPlanning
    Camps -.-> Teams
    Camps -.-> Tickets
    Cantina --> Settings
    Cantina --> Shifts
    CityPlanning --> Auth
    CityPlanning --> Containers
    CityPlanning --> Settings
    CityPlanning -.-> Camps
    CityPlanning -.-> Teams
    Consent --> Auth
    Consent --> Email
    Consent --> Notifications
    Consent -.-> Onboarding
    Consent -.-> Teams
    Consent -.-> Users
    Containers --> Auth
    Containers --> Settings
    Containers -.-> Camps
    Containers -.-> CityPlanning
    Cron --> Auth
    Debug --> Consent
    Debug --> Email
    Debug --> Settings
    Debug --> Shifts
    Debug -.-> Tickets
    Development --> Auth
    Development --> Budget
    Development --> Consent
    Development --> Roles
    Development -.-> Camps
    Development -.-> CityPlanning
    Development -.-> Teams
    Development -.-> Users
    Email --> Settings
    Email -.-> Users
    Events --> Auth
    Events --> Calendar
    Events --> Camps
    Events --> Email
    Events --> Settings
    Expenses --> Audit
    Expenses --> Auth
    Expenses --> Budget
    Expenses --> Email
    Expenses --> Holded
    Expenses --> Notifications
    Expenses --> Permissions
    Expenses --> Preapprovals
    Expenses -.-> Finance
    Expenses -.-> Teams
    Finance --> Budget
    Finance --> Email
    Finance --> Expenses
    Finance --> Holded
    Finance --> Pleo
    Finance --> Settings
    Finance --> Stripe
    Finance -.-> Tickets
    Gate --> Auth
    Gate --> EarlyEntry
    Gate --> Settings
    Gate -.-> Tickets
    Gdpr -.-> Users
    Google --> Auth
    Google --> Email
    Google --> Notifications
    Google --> Permissions
    Google --> Settings
    Google -.-> Teams
    Google -.-> Users
    Governance --> Auth
    Governance --> Calendar
    Governance --> Consent
    Governance --> Email
    Governance --> Google
    Governance --> Notifications
    Governance -.-> Teams
    Grants --> Auth
    Grants --> Email
    Grants --> Notifications
    Grants --> Settings
    Grants -.-> Users
    Guide --> Auth
    Guide -.-> Camps
    Guide -.-> Teams
    HiEvents --> Stripe
    HiEvents -.-> Tickets
    Holded --> Audit
    Holded -.-> Finance
    Issues --> Audit
    Issues --> Auth
    Issues --> Email
    Issues --> Notifications
    LLMs --> Auth
    LLMs --> Settings
    LowIncome --> Auth
    LowIncome --> Grants
    MailerLite --> Auth
    MailerLite --> Email
    MailerLite --> MailingList
    MailerLite -.-> Users
    MailingList --> Email
    MailingList --> Shifts
    MailingList -.-> Tickets
    Monitor --> Google
    Monitor --> Settings
    Notifications --> Email
    Onboarding --> Auth
    Onboarding --> Consent
    Onboarding --> Email
    Onboarding --> Governance
    Onboarding --> Notifications
    Onboarding --> Settings
    Onboarding --> Shifts
    Onboarding -.-> Teams
    Onboarding -.-> Users
    Permissions --> Auth
    Pleo -.-> Finance
    Preapprovals --> Auth
    Preapprovals --> Email
    Preapprovals --> Notifications
    Preapprovals -.-> Finance
    Pretix --> Stripe
    Pretix -.-> Tickets
    Rideshare --> Auth
    Rideshare --> Notifications
    Rideshare --> Settings
    Roles --> Auth
    Roles --> Permissions
    Scanner --> Calendar
    Scanner --> Consent
    Scanner --> EarlyEntry
    Scanner --> Events
    Scanner --> Settings
    Scanner --> Tickets
    Shifts --> Auth
    Shifts --> Calendar
    Shifts --> Consent
    Shifts --> EarlyEntry
    Shifts --> Email
    Shifts --> Google
    Shifts --> Notifications
    Shifts --> Permissions
    Shifts --> Roles
    Shifts --> Settings
    Shifts --> Teams
    Shifts -.-> Camps
    Shifts -.-> Onboarding
    Shifts -.-> Tickets
    Store --> Audit
    Store --> Auth
    Store --> Budget
    Store --> Holded
    Store --> Permissions
    Store --> Settings
    Store --> Stripe
    Store -.-> Camps
    Store -.-> Finance
    Store -.-> Teams
    Stripe -.-> Finance
    Surveys --> Auth
    Surveys --> Email
    Surveys --> Google
    Surveys --> Governance
    Surveys --> LLMs
    Surveys --> Permissions
    Surveys --> Shifts
    Surveys -.-> Teams
    Surveys -.-> Tickets
    Tasks --> Email
    Tasks --> Notifications
    Tasks --> Permissions
    Tasks --> Settings
    Tasks -.-> Teams
    Teams --> Audit
    Teams --> Auth
    Teams --> Consent
    Teams --> EarlyEntry
    Teams --> Email
    Teams --> Google
    Teams --> Notifications
    Teams --> Permissions
    Teams --> Roles
    Teams --> Settings
    Teams -.-> Camps
    Teams -.-> Tickets
    TicketTailor --> Tickets
    Tickets --> Audit
    Tickets --> Auth
    Tickets --> Budget
    Tickets --> Campaigns
    Tickets --> EarlyEntry
    Tickets --> Email
    Tickets --> Gate
    Tickets --> Governance
    Tickets --> Grants
    Tickets --> Settings
    Tickets --> Stripe
    Tickets -.-> Camps
    Tickets -.-> Finance
    Tickets -.-> Teams
    Tickets -.-> Users
    Users --> Audit
    Users --> Auth
    Users --> Cantina
    Users --> Consent
    Users --> Email
    Users --> Gdpr
    Users --> Google
    Users --> Notifications
    Users --> Shifts
    Users -.-> Camps
    Users -.-> Onboarding
    Users -.-> Teams
    Users -.-> Tickets
    Workgroups --> Auth
    Workgroups --> Calendar
    Workgroups --> Email
    Workgroups --> Google
    Workgroups --> Holded
    Workgroups --> Notifications
    Workgroups --> Permissions
    Workgroups --> Problems
    Workgroups --> Settings
    Workgroups --> Surveys
    Workgroups -.-> Finance
    YoungAdult --> Didit
    YoungAdult --> Grants
    YoungAdult --> Settings
    YoungAdult -.-> Tickets
```

<!-- END GENERATED -->
