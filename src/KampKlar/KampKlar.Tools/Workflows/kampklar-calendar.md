# KampKlar into the calendar

Put the KampKlar activities the children are going to in the assistant's Outlook calendar, "Familie (assistent)",
and keep them right. Make the changes without asking, then report what you did. Decisions behind this workflow:
`docs/features/kampklar-calendar.md`.

Before anything else, call `family_list_notes` and follow every note that applies here. The family wrote them to
correct earlier mistakes, so they win over your own reading of the sources, such as who an item is for.

## 1. Read KampKlar

Call `kampklar_list_activities` with `days` 42. Its answer ends with when each child was last synced. If a child
was synced more than a day ago, say so, suggest running `dotnet run --project src/Family/Family.Runner -- sync` first, and ask whether to go on with
the data as it is. Stop until the family answers.

The activities a child is going to have the status "Tilmeldt", "Udtaget" or "Til rådighed". Leave out "Ikke
svaret", "Frameldt", and activities marked as removed from KampKlar.

## 2. Read the calendar

Call `outlook_list_events` from today with `days` 42 and `withDescriptions` true. An event is this workflow's when
it is in "Familie (assistent)" and its description has a line `KampKlar <activity id>`.

If the answer says "Familie (assistent)" could not be read, stop and say so. Never decide that an event is missing
from a calendar you couldn't read: you would add it twice.

## 3. The event each activity should have

One event for each activity a child is going to:

- **Title:** the activity's title, a dash and the child's first name, such as `Fredagstræning – Alma`. Add
  ` (til rådighed)` when the status is "Til rådighed".
- **Time:** on the activity's date, from the meeting time to the end time. Without a meeting time, from the start
  time. Without any time, an all-day event.
- **Place:** the meeting place, or none.
- **Description,** one line each, leaving out lines with nothing to say:
  ```text
  KampKlar <activity id>
  Start <start>-<end>
  Mødested <meeting place>
  Pulje <pool>
  Status <status>
  ```
- **No alert.**

## 4. Make the calendar match

- An activity without its event: add it with `outlook_add_event`.
- An event whose title, time, place or description differs from what it should be: change it with
  `outlook_change_event`. Always send the whole description; leaving it out clears it, and the `KampKlar` line
  with it.
- An event that already matches: leave it.
- This workflow's event from today on whose activity is no longer one a child is going to (signed off, removed
  from KampKlar, or no longer listed): remove it with `outlook_remove_event`.
- Never touch events without a `KampKlar` line, events in other calendars, or events before today.

If Outlook refuses a change because it is busy, wait a little and try once more; if it still fails, leave it.

## 5. Report

A short list, one line per change: what was added, what was changed (and what changed in it), and what
was removed. Then how many events were already right, and anything that failed or was left undone.
