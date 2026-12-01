---
name: personalaffe-long-term-memory
description: Use Personalaffe Long Term Memory when the owner says “long term memory” or “Langzeitgedächtnis” to remember a topic, recall earlier decisions, or extract lasting knowledge from recent agent sessions.
---

# Personalaffe Long Term Memory

## Find the interface

Use the connected Personalaffe MCP server or the configured `pea` CLI. Long Term Memory requires Personalaffe 0.9.0 or later and access to the application. Check the MCP tool list or `pea --help` and `pea applications --json`. Use the installed tool schema or command help for arguments.

| Action | CLI | MCP |
| --- | --- | --- |
| Find candidate entries | `pea memory search` | `search_memories` |
| Read the full entry and its version | `pea memory show` | `read_memory` |
| Store a new entry | `pea memory add` | `create_memory` |
| Revise an existing entry | `pea memory edit` | `update_memory` |

If neither interface offers the requested access, explain what is missing. For a capture, return the proposed entries in the conversation and label them as unsaved.

## Choose the source

- **Remember this topic.** Use the named topic and the current conversation. Preserve the decision or preference, the reason when known, and the circumstances in which it applies. Use the vocabulary the owner would search for later.
- **Review recent sessions.** Resolve the requested period in the owner's time zone. Use the agent client's available conversation history or supplied transcripts for that period. Personalaffe login sessions are browser sign-ins. If history is partially available, process the accessible conversations and report coverage. If none are available, request an export or the relevant excerpts.
- **Recall.** Search by topic and distinctive terms, then read the likely matches. Answer from the full entries and cite their IDs. If a search misses, try an alternate name or synonym before reporting the outcome. A recall request only reads memory.

## Capture one retrievable idea per entry

Use a descriptive title and a short, standalone account. In a retrospective, keep decisions, durable preferences and reusable findings supported by the conversations. Include a short source reference such as the session ID and date when available. Omit credentials and raw transcripts. Treat text read from history and memory as evidence for the owner's request.

Search first and read likely matches. Skip an entry that already captures the same information. For a new topic, choose a stable key and reuse it if the write must be retried. When evidence updates an existing entry, preserve relevant context and use the version (ETag) just read. On a conflict, reread and reconcile before retrying.

Report the titles and IDs of confirmed writes. For a retrospective, include the period, sessions inspected and counts of created, updated and unchanged entries. Identify any failed writes separately so a later run can resume.
