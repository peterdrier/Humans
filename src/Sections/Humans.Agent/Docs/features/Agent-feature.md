<!-- freshness:triggers
  src/Sections/Humans.Agent/**
-->
<!-- freshness:flag-on-change
  Agent use cases: grounded questions, conversation history, quality review, emergency disable and operational status. Functional rules live in Agent.md.
-->

# Agent use cases

The Assistant helps humans understand Nobodies operations using the system's documentation and their own account context. It reduces routine questions to coordinators and helps a human draft an issue when an answer needs follow-up.

[Agent.md](../Agent.md) owns the routes, access rules, tool contracts, streaming behavior, usage accounting and retention policy.

## US-40.1 — Ask a grounded question

As a signed-in human, I want to ask how the system works and receive an answer grounded in the documentation and my current state, in my preferred language. When the answer needs a coordinator, I want a drafted issue that I can review before submitting.

## US-40.2 — See my past conversations

As a signed-in human, I want to review my previous conversations so I can find an earlier answer or pick up a thread.

## US-40.3 — Review agent behavior

As a Board member or Admin, I want to review conversations, unanswered turns and the context sent to the provider so I can spot-check answer quality and improve the grounding documentation.

## US-40.4 — Disable the agent

As an Admin, I want to disable the agent globally so I can respond to abuse or a provider outage.

## US-40.5 — See operational status

As a Board member or Admin, I want to see usage, estimated spend and unanswered turns together so I can assess the agent's operation without opening each conversation.
