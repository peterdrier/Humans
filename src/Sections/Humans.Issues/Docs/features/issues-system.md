<!-- freshness:triggers
  src/Sections/Humans.Issues/**
  src/Sections/Humans.Backdoor/Controllers/BackdoorIssuesController.cs
  src/Sections/*/Section.cs
-->
<!-- freshness:flag-on-change
  Issues entities, controller routes, API surface, status transitions, section routing, or handler-vs-reporter auth rules may have changed; verify the auth matrix and routes table.
-->

# 28 — Issues System

Humans report problems, questions and feature requests in the app, then discuss them with the section's handlers. [Issues.md](../Issues.md) owns routing, visibility, states, screenshots, notifications, retention and API contracts. [Backdoor.md](../../../Humans.Backdoor/Docs/Backdoor.md) owns external authentication and connection management.

## User Stories

### US-28.1: Submit an issue

As a signed-in human, I open Create issue from the help widget on my current page, or use the full New issue form. I describe the problem, optionally attach a screenshot and choose an area when automatic page-based routing needs correction. Validation feedback lets me fix the submission before retrying.

### US-28.2: Triage my section's queue

As a handler, I filter and search the issues I may handle, select one in the queue and work from its detail panel. I can record progress, assign responsibility or link a GitHub issue. As a reporter, I use the same Issues entry point to follow my own reports.

### US-28.3: Use external tools

As an operator using an external integration, I list issues, inspect conversations, create a report for a known reporter or perform authorized triage through the Backdoor API. The personal key acts with its owner's access and records that person as actor. Read-only MCP tools let a signed-in caller retrieve the issues and threads they may see.

### US-28.4: Notice when a reply or action is needed

As a reporter or handler, I receive the applicable notifications when an issue is submitted, commented on, assigned or changes status. The Issues menu badge helps me find actionable work; handler replies can also reach the reporter by email in their supported preferred language.

### US-28.5: Continue the conversation

As a reporter or handler, I discuss the issue in its chronological thread alongside recorded activity. A reporter's new comment can reopen a closed issue; a handler can reply and resolve it together when the answer completes the work.

### US-28.6: Correct the routing

As a handler, I move an unfinished issue to the appropriate section when it reached the wrong queue. The section's declared owners then receive it through their own queue, while an unowned area goes to Admin.
