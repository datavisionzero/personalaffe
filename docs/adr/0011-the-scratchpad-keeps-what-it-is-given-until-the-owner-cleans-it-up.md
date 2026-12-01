# The Scratchpad keeps what it is given until the owner cleans it up

This replaces two parts of
[ADR 0005](./0005-the-scratchpad-keeps-nothing-and-its-clock-runs-from-the-last-change.md):
the sweep that destroyed unpinned entries a configured period after their last
change, and "there is no empty the Scratchpad". Everything else in 0005 still
holds: a deleted entry is destroyed rather than set aside, one `PUT` carries
the text and the pin, deleting one entry asks first in the browser, and the
screen is plain text.

## Why the sweep went

The owner put notes in the Scratchpad and found them gone a week later. Seven
days is reasonable for a password pasted between two devices, but the
Scratchpad is also where things get put down to deal with later, and the sweep
took those without anybody asking. `expires_at` on every row was the only
warning, and nobody reads a date as a warning.

The owner's call: **nothing in the Scratchpad is destroyed unless somebody asks
for it.** The instance no longer sweeps it, `PERSONALAFFE_SCRATCHPAD_RETENTION`
is gone, and `expires_at` is gone from the entry and from the home page's tile.
An instance that still has the variable set starts and ignores it, so an
upgrade does not fail on an old `.env`.

## Cleanup, and why it is the owner's

Old entries now leave through **Cleanup**, a button on the Scratchpad screen. It
takes every entry that is **not pinned** and was **last changed 30 days ago or
earlier**.

- **It says the number first.** `GET /api/scratchpad/cleanup` answers the
  count and the moment it was counted at; the confirmation shows the count,
  and a Scratchpad with nothing old enough gets "Nothing to clean up" rather
  than a button that deletes nothing.
- **The moment travels back.** `POST /api/scratchpad/cleanup` takes that
  `changed_before` rather than working out its own, so it destroys what the
  dialog said and nothing that became old enough while it was open. An entry
  edited or pinned in the meantime is no longer in it. `removed` is never more
  than `count`. A moment younger than 30 days is `validation`, so the endpoint
  cannot be used to reach something newer.
- **The age counts from `updated_at`**, for the reason 0005 gave the sweep: an
  entry edited this morning is not old because it was pasted two months ago,
  and an entry unpinned after a year counts as changed at the unpinning.
- **Pinning keeps an entry through every Cleanup.** The pin keeps its meaning;
  what it protects against is now an act the owner confirms, not a clock.
- **The owner's alone**, as emptying the Trash is. Agent access with
  `read_write` may still destroy one entry, as 0005 decided. Destroying
  everything old at once is not one entry, and a token that can do it is a
  token that can empty the Scratchpad.
- **30 days is a constant**, not a variable. It is not a retention any more:
  nothing happens at 30 days unless the owner presses the button. An operator
  has nothing to tune.

The count and the removal are one query written once
(`ScratchpadEntries.UnchangedSince`), so what the owner is shown and what is
removed cannot become two different questions.

## What it costs

The Scratchpad can now grow without bound. The list is still limited, with
`has_more`, so a large Scratchpad is a long list and not a large response, and
an owner who lets it grow has one button that makes it small again.

`pea` has no `cleanup` verb. It is the owner's act, `pea` is mostly used with an
agent's token, and an agent cannot run one; the browser is where the
confirmation is. `pea scratchpad list` shows the last change in the column where
the expiry was, because that is the date a Cleanup goes by.

`RetentionService` now runs two sweeps, the Trash's and the storage tidy-up.
`TheSafeguardsHoldTests` asserts that nothing in it can reach the Scratchpad,
because putting the Cleanup in the hourly loop out of habit would bring back
exactly what this decision removed.
