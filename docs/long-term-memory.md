# Long Term Memory

Long Term Memory stores durable facts, preferences and decisions across agent conversations. The owner sees its footprint on the dashboard. Agents with access can use the same entries through CLI and MCP.

## Using the skill

Connect a client that supports the MCP Skills extension to [the workspace MCP server](operations.md#connecting-a-remote-mcp-client). The client can discover `personalaffe-long-term-memory` through `skills/list`, retrieve its manifest through `skills/get`, and read its instructions through `resources/read`.

Clients with local skill discovery can use the [repository skill](../.agents/skills/personalaffe-long-term-memory/SKILL.md) or install the skill archive attached to the GitHub release. For CLI access, follow the [pea setup guide](cli.md).

In Settings, enable Long Term Memory and give the agent read or read/write access under Agent access. Ask the agent to use **long term memory**.

| Ask the agent | Expected result |
| --- | --- |
| “Halte unsere Entscheidung zur Backup-Frist im long term memory fest.” | Read the current discussion, find any existing entry, and save the agreed duration, scope and reason under one topic. Return the entry ID. |
| “Durchsuche meine Sitzungen der letzten drei Tage und lege hilfreiche Entscheidungen im long term memory ab.” | Review the sessions available to the agent in the requested period. Extract lasting decisions, merge overlapping evidence, and report coverage, new entries, updates and skips. If history is unavailable, identify the missing source. |
| “Was steht im long term memory zur Backup-Frist?” | Find the topic, read the matching entry and answer with its scope, source date and ID. |

The agent reads conversations through its own client. Personalaffe receives only the selected summaries and source references. A session reference can be an opaque ID plus date, or a short source description when the client provides no stable link.

## What an agent stores and finds

Keep one independently updatable fact or decision per entry. Use a stable topic key, a title in the owner's vocabulary and a standalone Markdown body. Tags help narrow a search. Sources are short references that another agent can recognise. Save the following as `entry.json` to try the commands below.

```json
{
  "key": "infrastructure/backup-retention",
  "title": "Production backup retention",
  "body": "Keep nightly production backups for 30 days so we can recover a month of changes.",
  "tags": ["backup", "retention"],
  "sources": ["Infrastructure review, 2026-12-01"]
}
```

Search returns compact, ranked matches. Use `--key` to find an exact topic and `--tag` to narrow results. Read a match by ID for its full text, sources and version. Keys are immutable and can contain slash-separated topic segments. A body can contain up to 64 KiB of UTF-8 text.

## CLI and MCP contract

Both clients use the same HTTP operations under `/api/memory`. Use `--file -` to supply a record on stdin. MCP writes accept the record in `body` and guarded writes take the version in `if_match`.

| Purpose | CLI | MCP tool |
| --- | --- | --- |
| Find candidates | `pea memory search 'backup' --tag retention --json` | `search_memories` |
| Read one entry | `pea memory show ID --json` | `read_memory` |
| Create from a structured record | `pea memory add --file entry.json --json` | `create_memory` |
| Update after reading | `pea memory edit ID --file entry.json --if-match VERSION --json` | `update_memory` |
| Move to Trash | `pea memory rm ID --if-match VERSION` | `delete_memory` |
| Read dashboard figures | `pea memory stats --json` | `read_memory_stats` |

A repeated create with the same key and identical record returns the existing ID. Different content for an occupied key produces a conflict. On a conflict, read the entry, merge supported changes and deduplicate sources, then update with the version read. Use the returned `updated_at` or ETag for `VERSION`. A stale version requires a fresh read. A key stays reserved while its entry is in Trash. Reprocessing an unchanged session should produce zero new entries and zero updates.

## Owner dashboard

The **Long Term Memory** tile reports database space allocated to the memory table and its indexes, including out-of-line storage. Active content is the combined UTF-8 byte length of titles and bodies. Select one of the five largest entries to see its content and sources.

The tile counts entries and text bytes in Trash separately. Database allocation includes metadata, tags, sources, indexes, retained rows and free space inside the relation. Moving an entry to Trash immediately changes active content totals. Physical allocation can stay the same even after purge.

## Access and lifecycle

The application identifier is `long_term_memory`. Existing agents start with `none`. Grant `read` for recall or `read_write` for capture and updates. Agents with a memory grant share the owner's store, so a later agent can recall an earlier agent's decision. Memory has its own search. Turning the application off preserves its contents. Deleted entries follow the workspace's Trash retention and restore rules. The instance backup includes memory entries and source references.
