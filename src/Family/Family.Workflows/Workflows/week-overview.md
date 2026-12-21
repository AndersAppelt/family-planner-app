# Week overview

Gather the family's next seven days, today included, from the Outlook calendars, Aula and KampKlar, and publish
them as one day-by-day page. Only read: don't add, change or remove events, and don't answer invites. Decisions
behind this workflow: `docs/features/week-overview.md`.

The family may have turned an app off. If an app's tools aren't offered, leave that source out of every step and say
on the page which app isn't included.

Before anything else, call `family_list_notes` and follow every note that applies here. The family wrote them to
correct earlier mistakes, so they win over your own reading of the sources, such as who an item is for.

## 1. Check the data

Call `aula_status`. KampKlar's sync time is at the end of `kampklar_list_activities` (step 2). If either was last
synced more than a day ago, say so on the page and in the chat, and suggest running `dotnet run --project src/Family/Family.Runner -- sync`; go on
with the data as it is.

## 2. Read

- **Calendars:** `outlook_list_events` from today with `days` 7 and `withDescriptions` true. If it says a calendar
  could not be read, name that calendar on the page: the week may be missing events.
- **KampKlar:** `kampklar_list_activities` with `days` 7, and `kampklar_list_changes` with `days` 7 for what moved
  or was cancelled.
- **Aula's calendar:** `aula_list_events` with `days` 7, without lessons.
- **Aula's text:** `aula_list_weekly_letters` with `weeks` 2 and `aula_read_weekly_letters` for this week and next;
  `aula_list_threads` and `aula_list_posts` with `weeks` 1, then `aula_read_thread` and `aula_read_post` for each.
  Open the PDFs attached to those posts and messages with `aula_get_attachment` (if one comes back as a saved file,
  read that file); skip other kinds of file.

## 3. Put the week together

One list of items per day, by time:

- **Events** from the calendars, Aula's calendar and KampKlar. An item in several sources is shown once: the
  assistant's calendar already holds KampKlar activities (a `KampKlar` line in the description) and approved Aula
  findings (an `Aula` line).
- **To bring or hand in:** things to bring, forms, payments and deadlines on a day this week, from Aula's text.
  Leave out homework and the weekly routines that never change (library books, PE kit), unless something is
  different this week.
- **Needs an answer:** KampKlar activities this week with the status "Ikke svaret".
- **Changed:** what KampKlar's changes or a later Aula message moved or cancelled this week.
- **Not in a calendar yet:** Aula events and deadlines this week that no calendar holds. Suggest running
  `aula_calendar` to propose them.

Then look across the week for **clashes and gaps**: events that overlap, and times when two children must be in
different places or someone must drive or pick up. Point them out; don't decide who does what.

## 4. Publish the page

Publish one page (an artifact) if this app can; it stays private until the family shares it. Otherwise give the
same overview as text in the chat.

- At the top: the week's dates, the clashes and gaps, what needs an answer, and what is not in a calendar yet.
- Then one section per day, with each item's time, what it is, who it is for, and its place. Mark items to bring,
  deadlines and changes so they stand out.
- At the bottom: when each source was last synced, and any calendar that could not be read.
- Plain and readable on a phone. Use the children's names only on the page, never in a file in the repository.

## 5. Report

In the chat: the page's link, and one or two lines on what stands out this week.
