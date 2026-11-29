# PNMT 1.32: checklists, the day's responsible's morning and evening check, the shift log, and the menu group Operations

## What's new

### The menu group *Operations*

- **A new group, *Operations*,** right after *Overview*, open: ***Checklists***, the ***Availability plan*** and
  ***Responsibilities***. The last two moved out of *Admin*.
- **Their paths moved to `/operations/…`.** Every old `/admin/availability…` and `/admin/responsibilities…` link redirects, with its
  tab, id and query, so bookmarks, e-mails and MCP links keep working.

### Checklists

- **A checklist** is set up once and filled out often:
  - **sections of items**: a checkbox, a value with a unit and a range (the server room's temperature), or a short text;
  - **each item** has help, a knowledge base page beside it, *required*, *not applicable allowed*, and a photo setting;
  - **every save is a revision,** and a run keeps the one it was started with, so an old run shows exactly what was asked.
- **Making them:**
  - an editor with a preview;
  - *Duplicate*;
  - *Import from a page*, which turns a knowledge base page's headings and task lists into sections and items;
  - *Archive*;
  - *Print*, for a clipboard.
- **Links** to knowledge base pages, hosts, locations and responsibilities. Their pages show the checklist, with *Start*.
- **A run** is one fill-out, kept for good:
  - made for a phone, saved with every tick; several people can fill one run together, and each tick names its person;
  - **each item** is done, not applicable with a reason, or a problem, and **takes a one-line comment**. A value outside its range is
    a problem;
  - **photos:** the browser shrinks a phone's photo before it goes up;
  - **completing** shows a summary first, and takes a **handover note** for whoever is next;
  - **late:** a run done after its deadline, or after it was missed, is marked so.
- **Assignments say who fills a checklist and when:**
  - **who:** the day's responsible from the availability plan (with its fallbacks), a responsibility (its escalation order), a
    person, a group's working members, or anyone, with a stand-in for when nobody is there;
  - **when:** the start or the end of the working day, a time on chosen weekdays, weekly, monthly, or when needed;
  - **closed days** have no run, unless the assignment says *also on closed days*;
  - **the morning check and the evening check** of the day's responsible are two assignments: at the start of the working day, and
    an hour before its end.
- **When a run isn't done:**
  - **e-mails:** the person is reminded 15 minutes before the deadline, told at the deadline, and then the next in the chain is told
    every 30 minutes, in working hours. The owner hears of problems;
  - **a sensor per assignment** (a warning by default, or a failure): overdue, missed, done with problems. The team's notification
    rules, Pushover and boards react as for any sensor. *Acknowledge* closes it with a note.
- **Seeing it** (*Operations → Checklists*):
  - ***Today***: your runs, everyone's, and *Start*;
  - ***Runs***: every run, filtered and as CSV;
  - ***Log***, **the shift log**: a day per row, with the day's responsible, its runs and the handover notes. The evening's note shows
    at the top of the next morning's run;
  - **a checklist's page:** its assignments, a calendar of its runs (morning and evening as two rows), each item's history, and its
    revisions.
- **Elsewhere:**
  - marks on the availability plan's days, and *Checklists done* per person on its *Status* tab;
  - a line on the dashboard for whoever has a run due;
  - Cookie's *Needs you*;
  - the board element *Checklists today*;
  - the knowledge map;
  - the global search, which also finds a day's runs (`morning 28.11.`, `yesterday`).
- **Cookie and MCP** read checklists, runs and the shift log. Over MCP, *Checklists: Edit* also changes checklists and assignments.
  **No tool fills a run:** a checklist's worth is that a person looked.

## Updating from 1.31

In the `deploy/` folder: `git pull`, then `./update.sh --tag v1.32.0`. It takes a backup first.

- **Three migrations:** the checklists' tables and their settings row, the assignments' sensor and group columns, and the items'
  photos. Nothing else changes until someone makes a checklist.
- **The agents are unchanged.** Servers keep running their 1.31 agent.
- **A new rights area, *Checklists*** (View, Run, Edit, Manage), **granted to nobody.** Admins have it all. Give the groups who fill
  checklists *Run*, and who set them up *Edit* (*Admin → Groups*). Whoever a run is for fills it without any right.
- ***Availability plan* and *Responsibilities* are under *Operations* now,** not *Admin*. Old links redirect.

### Setting up the morning and evening check

1. *Operations → Checklists → New*, or *Import from a page* if a knowledge base page already holds the list.
2. On the checklist's page, under *Assignments*, add *Morning*: *the day's responsible*, *start of the working day*, due in 60 minutes.
3. Add *Evening*: *the day's responsible*, *end of the working day* minus 60 minutes, due at its end.
4. The working hours and holidays are the availability plan's (*Operations → Availability plan → Settings*).

## Good to know

- **Runs are kept for good** by default. `Checklists__KeepRunsYears` deletes older runs and their files every night.
- **A photo** is an image up to `KnowledgeBase__MaxImageBytes` (2 MB), as a page's images are. The browser shrinks a phone's photo to
  2,048 px first. HEIC is refused with a plain message on browsers that can't read it.
- **The e-mails** are on *Account → Notifications*: a run opens (off), due soon, overdue, a problem (for the owner).
- **A sensor's host** is the PNMT host by default, or the one chosen on the assignment or under *Settings*.
- **Cookie and MCP never start, tick or complete a run.**
- **The plan:** docs/checklists-plan.md, with, in §19 *As built*, where the build differs from it.
