# Aula into the calendar

Find the events and deadlines in Aula that the family should not miss, and propose them for the assistant's
Outlook calendar, "Familie (assistent)". Change the calendar only after the family says yes. Decisions behind this
workflow: `docs/features/aula-calendar.md`.

Before anything else, call `family_list_notes` and follow every note that applies here. The family wrote them to
correct earlier mistakes, so they win over your own reading of the sources, such as who an item is for.

## 1. Check the Aula data

Call `aula_status`. If Aula last changed more than a day ago, say so, suggest running `dotnet run --project src/Family/Family.Runner -- sync` first,
and ask whether to go on with the data as it is. Stop until the family answers.

## 2. Read Aula

- **Aula's calendar:** `aula_list_events` with `days` 30, without lessons. Parent-teacher meetings, trips, theme
  days, holidays and other school events count; the class schedule does not.
- **Weekly letters:** `aula_list_weekly_letters` with `weeks` 2, then `aula_read_weekly_letters` for each week it
  lists.
- **Messages:** `aula_list_threads` with `weeks` 2, then `aula_read_thread` for each thread.
- **Posts:** `aula_list_posts` with `weeks` 2, then `aula_read_post` for each post.
- **Attached PDFs:** dates and details are often only in them, such as an activity plan or an invitation. Open each
  PDF attached to a post or to a message from the last 2 weeks with `aula_get_attachment`, and read it like the
  text. Skip other kinds of file, such as a .docx copy of a PDF or a picture. If the PDF comes back as a saved
  file instead of its pages, read that file.

From the letters, messages, posts and PDFs, take only what happens on a known day from today on and needs the family to
do something or be somewhere: an event, a deadline (a form to sign, a payment), or something to bring on a day.
Leave out homework, general news, and anything without a day you can tell. If a later message changes an earlier
one, the later one wins.

## 3. Read the calendar

Call `outlook_list_events` from today with `days` 62 and `withDescriptions` true. An event is this workflow's when
it is in "Familie (assistent)" and its description has a line starting with `Aula `.

If the answer says "Familie (assistent)" could not be read, stop and say so. Never decide that an event is missing
from a calendar you couldn't read: you would propose it twice.

## 4. The event each finding should have

- **Title:** short and plain, with the first name of the child it is for, such as `Forældremøde – Alma`, or
  `Medbring madpakke – Alma` for something to bring. Without a child, no name.
- **Time:** the time Aula gives. A deadline or something to bring is an all-day event on its day. Without a time,
  an all-day event.
- **Place:** the place Aula gives, or none.
- **Description,** one line each, leaving out lines with nothing to say. The first line names the source:
  ```text
  Aula kalender | Aula ugebrev <ISO week> | Aula tråd <thread id> | Aula opslag <post id>
  <the PDF's name, when the finding came from one>
  <one or two lines of what to know or do, in the source's own words where they are short>
  ```
- **No alert.**

## 5. Propose

Compare with this workflow's events. An event matches a finding when its source line is the same and it has the same
title or the same day.

- A finding without its event: propose to add it.
- An event whose title, time, place or description differs from its finding: propose the change, saying what
  changes.
- An event that already matches: leave it, and don't list it.
- This workflow's event from today on whose finding is gone (Aula marks the calendar event as removed, or a later
  message cancels it): propose to remove it. An event whose source you didn't read this time (an older message,
  letter or post) is not gone: leave it.
- Never touch events without an `Aula ` line, events in other calendars, or events before today.

Show the proposals as one numbered list, grouped as add, change and remove, each with its day, time, title and
where it came from. Ask which to carry out ("all", "1, 3", "none"). Stop until the family answers.

## 6. Carry out what the family approved

Use `outlook_add_event`, `outlook_change_event` and `outlook_remove_event`. When changing, always send the whole
description; leaving it out clears it, and the `Aula` line with it.

If Outlook refuses a change because it is busy, wait a little and try once more; if it still fails, leave it.

## 7. Report

A short list of what was added, changed and removed, and anything that failed or was left undone.
