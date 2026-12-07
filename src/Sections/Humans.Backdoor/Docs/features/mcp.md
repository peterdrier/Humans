<!-- freshness:triggers
  src/Sections/Humans.Backdoor/**
-->
<!-- freshness:flag-on-change
  MCP connection journeys: API-key setup, Sign in with Humans approval, connection checks and revocation. Functional rules live in Backdoor.md.
-->

# Backdoor MCP connection use cases

An MCP connection lets an agent discover and call the tools a human may use, rather than requiring the human to describe every REST route. Each call acts with that human's access.

[Backdoor.md](../Backdoor.md) owns endpoint authentication, tool authorization, OAuth, token and connection storage, lifetimes, audit and GDPR rules. Each section owns the behavior of its tools.

## Connect tooling with a key

As an eligible API-key owner, I want to configure my tool with the MCP address and my key so it can discover the operations available to me.

## Connect an app

As a human eligible to connect an app, I want to use Sign in with Humans so I can connect Claude, Claude Code, Codex or another app without creating an API key.

The connection journey is:

1. Open the Connected apps/API keys page and add the displayed MCP address to the app (a custom connector in Claude; `codex mcp add` and `codex mcp login` in Codex); nothing else to type. Apps that only offer automatic registration (DCR), such as Cursor today, cannot connect.
2. Sign in to Humans when the authorization tab opens.
3. Review the app and return address, then allow or deny the connection. Approve only a sign-in you started yourself.
4. Return to the app and use the tools it is allowed to list.

## Open the address in a browser

As a person who pastes the MCP address into a browser, I want to be told it is for AI apps and how to add it to Claude, Claude Code or Codex, without signing in. Only a request asking for HTML gets this page; MCP clients are unaffected.

## Check the connection

As an Admin or Board member using `hello`, I want to see which Humans server answered and who I am signed in as so I can distinguish production from staging and spot a wrong account.

## Revoke a connection

As a connected human, I want to see and revoke my app connections so I can end an app's access. As an Admin, I want to revoke a connection on someone's behalf when necessary.
