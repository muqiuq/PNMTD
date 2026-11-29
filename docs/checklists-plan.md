# Plan: checklists, and a team menu for the checklists, the availability plan and the responsibilities

| | |
|---|---|
| Status | **Built (§19 *As built*). Released in 1.32.0;** [release-notes-1.32.md](release-notes-1.32.md). |
| Revision | 2: **the review's answers** (§16): the group is ***Operations***, at `/operations/…`; every item can get **a one-line comment**; the rest as proposed.<br>1: the first draft |
| Date | 2026-11-29 |
| Source | The request of 2026-11-29; the stub `docs/checklist-shift-log-protocol.md` ("Checklist – shift log protocol") |
| Scope | **Checklists:** sections of checkboxes (and a few other kinds of item), each fill-out kept as a *run* that can be looked at later; **assignments:** who fills a checklist and when, the day's responsible in the morning and in the evening first; **reminders and alerts** when a run isn't done; **the shift log**, the day's runs and handover notes; links to **knowledge base pages**, hosts, locations and responsibilities. **A new menu group** for the checklists, the availability plan and the responsibilities |
| Goals | <ol><li>**A checklist is set up once and filled out often.** Every fill-out is kept, with who ticked what and when (§4, §5).</li><li>**The day's responsible fills the morning and the evening checklist,** found and reminded by PNMT, using the availability plan's people and working hours (§6, §7).</li><li>**A run that isn't done is noticed:** the person is reminded, the next one in the chain is told, and the team's notification rules see it (§7).</li><li>**What happened during the day can be read later,** per day, with the handover from one responsible to the next (§8.3).</li><li>**The team's pages are together in the menu,** out of *Admin* (§3).</li></ol> |
| Not in scope | Projects, tickets or a task tracker: a checklist is a routine, not a to-do list with assignees per item (Redmine is that). Approval workflows (a second person signs off). Checklists that start by themselves on a sensor's failure (§17). Filling out checklists through Cookie or MCP (§9). Offline filling without a connection to PNMT |
| Depends on | **The availability plan** (`AvailabilityPlan.ResponsibleOn`, `ChainOn`, `WorkingCalendar`; docs/availability-extensions-plan.md). **Responsibilities** (`EscalationOrder`; docs/responsibilities-plan.md). **The knowledge base's links** (docs/knowledge-base-extensions-plan.md §7). **People's notifications** (`UserNotifications`). **The sensor pipeline,** as for licences (`SensorType.LICENSE`, docs/licences-plan.md §5). **Acknowledging** (docs/fix-run1-plan.md §4). **The files folder** (`FileStore`, `FileUses`) |
| Target | 1.32.0 (migrations, so a minor version; 1.31.0 is out) |

**Words.**

- ***A checklist*** is the template: a name, a description, and **sections** of **items**. It is set up once and changed rarely.
- ***A run*** is one fill-out of a checklist. It holds each item's outcome, who ticked it and when, notes, and the handover note. **A run is what "every time a checklist gets filled out, we can see this" keeps.**
- ***An assignment*** says who fills a checklist and when: *the day's responsible, at the start of the working day*. A checklist can have several (*Morning*, *Evening*), or none (filled when needed). The request calls these *tasks*.
- ***An occurrence*** is one due date of an assignment: *Morning, 2026-12-01*. PNMT makes a run for each.
- ***The day's responsible*** is the availability plan's: the person set for the day, then the fallback, then the global fallback. That is not the *Responsibilities* page, which says who owns which area of work. This plan keeps the two words apart and says *a responsibility* for the latter.

---

## 1. The requirements

| # | Requirement | Where |
|---|---|---|
| R1 | A new menu group with a good name for the checklists, the availability plan and the responsibilities | §3 |
| R2 | Checklists can be created; they contain checkboxes in sections | §4 |
| R3 | Every fill-out is kept and can be seen | §5, §8 |
| R4 | A checklist can be assigned to tasks; one is the day's responsible, who fills one checklist in the morning and one in the evening | §6 |
| R5 | A checklist can be linked to knowledge base pages | §4.4 |
| R6 | *Whatever makes sense.* This plan adds:<ul><li>reminders and escalation;</li><li>a sensor per assignment;</li><li>the shift log with a handover;</li><li>values and notes;</li><li>photos;</li><li>importing a page's task list;</li><li>printing;</li><li>a board element;</li><li>Cookie and MCP reading it.</li></ul> | §5 to §9 |

---

## 2. Today

- **Nothing is a checklist yet.** The knowledge base has task lists (`- [ ]` in Markdown, the editor's *Task list* button), but they can't be ticked: the viewer disables them (`renderMarkdown.ts`). The dev seed's *Patch day checklist* is such a page.
- **The availability plan** stores the day's responsible and fallback per day (`availability_days`). `AvailabilityPlan.ResponsibleOn(day)` resolves the chain: responsible, fallback, global fallback user, then the global fallback group's working members, each only if they work that day. `ChainOn(day)` gives every step.
  - **Working hours** are per weekday and per holiday, in 0 to 6 periods (`WorkingCalendar`), in PNMT's time zone (`TZ`).
  - **There is no morning or evening** and no shift. The first period's start and the last period's end are the natural anchors.
- **Nothing recurs for people:**
  - Cookie's *duties* are deadline steps of Cookie's own cases (`cookie_duties`), not routines.
  - Responsibilities are information only and send nothing.
- **The closest thing to a shift log** is the availability plan's day comment and day notes.
- **The menu:** *Availability plan* and *Responsibilities* are in the folded *Admin* group (`layouts/navigation.ts`), at `/admin/availability` and `/admin/responsibilities`. Everyone in the plan sees the availability plan without the right (`inPlan`).

---

## 3. The menu: a group *Operations*

- **A new group, *Operations*,** directly after *Overview*, not folded:

| Entry | Icon | Path | Right |
|---|---|---|---|
| **Checklists** (new) | `pi pi-check-square` | `/operations/checklists` | *Checklists: View*, or something to fill today (§10.1) |
| **Availability plan** (moved) | `pi pi-calendar` | `/operations/availability` | *Availability: View*, or in the plan (`inPlan`), as today |
| **Responsibilities** (moved) | `pi pi-briefcase` | `/operations/responsibilities` | *Responsibilities: View*, as today |

- ***Operations*** (decided, §16): the three are how the team runs: who is there (the plan), who owns what (responsibilities) and what is done every day (checklists).
- **The old paths redirect:** `/admin/availability…` → `/operations/availability…`, `/admin/responsibilities…` → `/operations/responsibilities…`, with their tabs and ids. That is the same pattern as `/admin/cookie/hours`. Bookmarks, e-mails and MCP links keep working.
- **What changes with the move:**
  - **The drawer:** `navigation.ts`, and `navigation.test.ts`, which asserts the group labels and the folded groups.
  - **Breadcrumbs:** *Admin* → *Operations* (`AvailabilityView.vue`, `ResponsibilitiesView.vue`, `ResponsibilityView.vue`).
  - **Texts that say "Admin → Availability plan" or "Admin → Responsibilities":** the Documentation pages (`AvailabilityDocs.vue`, `ResponsibilitiesDocs.vue`), MCP tool descriptions (`ResponsibilityReadTools`, `ResponsibilityWriteTools`, `DeleteTools`), `docs/features.md` and deploy/README.
  - **The e2e specs'** `goto` paths (`availability.spec.ts`, `responsibilities.spec.ts`, `pages.spec.ts`).
  - **Links inside the app** use route names, so they don't change.
- **Rights don't change.** The group shows the entries a person may open, and disappears when none are left. *Admin* keeps its other entries.

---

## 4. Checklists

### 4.1 A checklist

- **Its fields:**
  - **name** (unique), **summary** (one line);
  - **description** (Markdown, written as a KB page is, with the same editor);
  - **owner:** the person told about problems (§7.3);
  - **colour**;
  - **archived** or not.
- **Sections:** a title, an optional help text, in an order. A checklist has at least one section and at most 30.
- **Items,** in a section, in an order, at most 200 per checklist:

| Field | |
|---|---|
| **Text** | What to check, short: *Last night's backups succeeded* (at most 200 characters) |
| **Help** | Optional Markdown: how to check it, what OK looks like |
| **Help page** | Optional: a KB page, opened beside the run (§4.4) |
| **Kind** | ***Check*** (a checkbox, the default); ***Value*** (a number with a unit and an expected range: *Server room temperature, °C, 18 to 26*); ***Text*** (a short answer: *Tape label*) |
| **Required** | On by default. A required item must be done, not applicable or a problem before the run can be completed |
| **Not applicable allowed** | Off by default. On, *N/A* needs a reason |
| **Photo** | None (default), optional, or required |

### 4.2 Revisions

- **Every saved change makes a revision.** A run keeps the revision it was started with, so an old run shows exactly what was asked then.
- **Items keep a stable key across revisions.** The run history can then follow one item over time: *Server room temperature* as a line, *Backups* as a row of ticks.
- **The *History* tab** lists the revisions with what changed (sections and items added, removed, moved, reworded), next to the audit log's entries.

### 4.3 Making checklists

- **The editor:**
  - sections and items, reordered by dragging;
  - each item's fields in place;
  - a preview as the run will look.
- ***Duplicate*** copies a checklist with its items, without its runs and assignments.
- ***Import from a page*** reads a KB page's Markdown:
  - its headings become sections, and its task list items (`- [ ]`, `- [x]`) become *Check* items;
  - text under an item becomes its help;
  - the page becomes a link.
  - The dev seed's *Patch day checklist* page shows how it works.
- ***Archive*** hides a checklist from *Start* and stops its assignments, and keeps its runs. A checklist without runs can be deleted (*Manage*).
- ***Print*** gives a plain page with empty boxes, for a clipboard in the server room. A printed run shows the ticks, who and when.

### 4.4 Links

- **A checklist links to KB pages, hosts, locations and responsibilities.** It has at most 50 links, in a table of its own (`checklist_links`), as responsibilities have (`responsibility_links`). KB page revisions stay as they are.
- **Each item can name one KB page** as its help page.
- **Where links show:**
  - **a KB page:** a *Checklists* panel in its aside lists the checklists that link to it or use it for an item. *Start* is offered for each, and *Import from this page* (§4.3);
  - **a host or location page:** a *Checklists* panel, with *Start* (§5.1); the run then remembers the host or location;
  - **a responsibility's page:** its checklists, and the assignments that go to it (§6.1);
  - **the knowledge map** (`KbMap`): checklists as nodes of their own, linked to their pages, hosts and locations (§14, step 4);
  - **the global search** finds checklists by name, summary and item text.

---

## 5. Runs: filling out a checklist

### 5.1 Starting

- **Scheduled:** PNMT makes the run for an occurrence (§6.3). The assignee finds it on *Today*, on the dashboard (§8.4) and in the reminder e-mail.
- **When needed:** *Start* on the checklist, on *Today*'s *Start a checklist*, or in the *Checklists* panel of a page, host or location.
- **Rights:** the assignee of a run fills it without any right (§10.1). Others need *Checklists: Run*.

### 5.2 Filling

- **The run page** works on a phone as well as at a desk. It has:
  - a header with the checklist, the assignment and its occurrence (*Morning check · Tuesday 1 December · due 09:00*), who it's for, and the progress (*12 of 20*);
  - **the handover** from the previous run of the shift log, if there is one (§8.3);
  - the sections, each foldable, with its progress.
- **Each item:**
  - ***Check*:** one large checkbox. *More* offers *Not applicable…* (with a reason) and *Problem…* (with a note, required);
  - ***Value*:** a field with its unit. The last run's value is shown beside it. A value outside the range is a problem, with a note;
  - ***Text*:** a field;
  - **a comment, on every item** (decided, §16): one line, at most 200 characters, optional. A problem needs one; N/A's reason is one;
  - **the help** (folded), its help page (opened in a side panel), and a photo.
- **Every change is saved at once,** with who and when. Nothing is lost when the phone locks. **Several people can fill one run** (one in the server room, one at the desk); each tick names its person.
- **Completing:** *Complete…* shows a summary first:
  - the required items still open, which block completion;
  - the problems;
  - a ***handover note*** (optional, at most 2,000 characters), for whoever is next.
  - A run with problems is *done with problems* (§5.3).
- **Late:** a run completed after its deadline is marked *late*. After its window it is *missed*, but can still be completed (*completed late*); the shift log shows both.
- **Reopening** a completed run needs *Checklists: Manage* and a reason, and is audited. It is for a mistaken tick, not for a second fill-out.

### 5.3 States

| State | When |
|---|---|
| **Waiting** | Made for an occurrence; it hasn't opened yet (§6.3) |
| **Open** | Opened, nothing ticked |
| **In progress** | Something ticked |
| **Done** | Completed, no problems |
| **Done with problems** | Completed, with at least one problem (an item marked so, or a value out of range) |
| **Missed** | The window ended before it was completed. It can still be completed, and is then *completed late* |
| **Skipped** | A closed day (a holiday, the weekend), or skipped by hand with a reason (*Checklists: Edit*) |
| **Cancelled** | An on-demand run given up, with a reason |

### 5.4 Photos and files

- **A photo per item,** or files on the run: the server room's thermometer, a rack, a screen.
- **Stored in the files folder,** as KB and licence files are (`FileStore`), with an owner kind of its own (`FileUses`, the run).
- **Served by the checklists' API with its rights,** as licence documents are, and kept in the backups' `files.tar`.
- **Images lose their metadata** (`FileStore` strips it), including the phone's location.

---

## 6. Assignments: who and when

### 6.1 Who

| Assigned to | Who fills it | The chain when they don't |
|---|---|---|
| **The day's responsible** | `ResponsibleOn(day)`: the plan's responsible, fallback, global fallback, the global fallback group's working members | `ChainOn(day)`'s later steps, then the assignment's stand-in |
| **A responsibility** | Its responsible | Its escalation order: deputy, global responsible, global deputy (`EscalationOrder`), then the stand-in |
| **A person** | That person | The stand-in |
| **A group** | Any member who works that day | The stand-in |
| **Anyone** | Anyone with *Checklists: Run* | None |

- **A stand-in** (a person or a group) is set on the assignment, as notification rules have one, for when the chain has nobody.
- **The assignee is resolved when the run opens,** and again at each reminder, so a change in the plan during the morning counts. Once someone has started the run, it stays theirs.
- **The day's responsible works only on working days and in working hours,** as notification rules to *the responsible* do. On a closed day, a day's-responsible assignment makes no run (it's *skipped*).

### 6.2 When

| Schedule | Opens | Example |
|---|---|---|
| **Start of the working day** | The day's first working period's start, plus an offset (0 by default) | *Morning check* at 08:00 |
| **End of the working day** | The day's last working period's end, minus an offset (60 min by default) | *Evening check* at 16:00 |
| **At a time** | A local time, on chosen weekdays | *UPS check* at 13:00, Monday to Friday |
| **Weekly** | A weekday and a time | *Server room walk* on Mondays at 10:00 |
| **Monthly** | A day of the month (1–28, or *last*), or *the first working day*, and a time | *Restore test* on the first working day |
| **When needed** | Never by itself | *Onboarding*, *Server installation* |

- **Each scheduled assignment has a deadline:** minutes after opening (60 by default), or the end of the working day.
- **Its window** ends at the next occurrence, or at the end of the day, whichever comes first. Then a run that isn't completed is *missed*.
- **The working hours and holidays are the availability plan's** (*Operations → Availability plan → Settings*), in PNMT's time zone. A *start* or *end of the working day* on a closed day makes no run. A time on a closed day is skipped too, unless the assignment says *also on closed days* (a weekend check by whoever is on call).
- **The request's case** is two assignments, which the dev seed and the empty state suggest:
  - ***Morning check*:** the day's responsible, at the start of the working day, due in 60 minutes;
  - ***Evening check*:** the day's responsible, 60 minutes before the end of the working day, due at its end.

### 6.3 Making runs

- **`ChecklistScheduler`,** a hosted service with a round every minute (`RunGuard`, behind `BackgroundTasks:Enabled`):
  - makes the next day's runs as *waiting*, at midnight local and whenever an assignment or the plan's hours change;
  - opens them at their time, resolving the assignee;
  - sends the reminders and escalations (§7.1);
  - marks the *missed* ones;
  - writes the assignments' sensors (§7.2).
- **One run per occurrence:** unique on (assignment, occurrence). A restart of PNMTD continues from the database.
- **Changing an assignment** changes the runs that haven't opened. Open and finished runs stay as they were.

---

## 7. Reminders and alerts

### 7.1 Reminders to the person

- **New kinds of people's notifications** (`UserNotificationKinds`), set on *Account → Notifications*:

| Kind | To | Default |
|---|---|---|
| **A checklist of yours opens** | The assignee | Off |
| **A checklist of yours is due soon** | The assignee, 15 minutes before the deadline (the assignment's setting) | On |
| **A checklist is overdue** | The assignee at the deadline; then, after the assignment's escalation time (30 min by default), the next one in the chain (§6.1), one step at a time | On |
| **A checklist you own has a problem** | The checklist's owner, when a run is *done with problems* | On |

- **E-mail, with a link to the run.** The e-mails go out through the existing pipeline: batching, a daily limit, and *Turn it off*.
- **The reminders follow working hours:** one due outside them waits for the next working period, as Cookie's reminders do. *Also on closed days* assignments remind whenever they are due.
- **The person's own dashboard** shows what is due (§8.4). Most mornings that is enough, without any e-mail.

### 7.2 A sensor per assignment

- **An assignment can have a sensor** (`SensorType.CHECKLIST`, 150), on a host of its choosing. By default that's the host *PNMT* of the system sensors; a *Server room* host is another choice.
- **It is on by default for scheduled assignments.** Its level is *Warning* by default, or *Failure*. **Like a licence's sensor, it is made and kept by the assignment:** nobody creates or changes it by hand, and no app reports to it.
- **Codes,** each with its warning twin (+500, docs/fix-run1-plan.md §3.4):

| Code | Name | When |
|---|---|---|
| 236 | `CHECKLIST_DONE` | The last occurrence's run is done, or nothing is due yet |
| 436 / 936 | `CHECKLIST_OVERDUE` | The open run is past its deadline |
| 437 / 937 | `CHECKLIST_PROBLEM` | The last run is *done with problems*, until the next run is done without, or the sensor is acknowledged |
| 438 / 938 | `CHECKLIST_MISSED` | The last run was missed, until the next run is done, or the sensor is acknowledged |

- **So the team's own notification rules apply:**
  - *To the responsible of the day*, with its stand-in and Pushover priorities;
  - a rule by host or importance;
  - boards' failing sensors;
  - Cookie's case book.
  - The personal e-mails (§7.1) and the sensor are independent: one tells the person, the other the team.
- **Acknowledging:** the sensor is acknowledgeable (docs/fix-run1-plan.md §4), so a missed check or a reported problem can be closed with a note, by someone with *Monitoring: Acknowledge*.

### 7.3 Problems

- **A problem is an item marked *Problem*,** or a value out of its range, always with a note.
- **It shows:**
  - on the run;
  - in the shift log;
  - on the checklist's *Runs* tab;
  - on the item's history.
  - The owner gets an e-mail (§7.1), and the sensor is *done with problems* (§7.2).
- ***Make a ticket…*** on a problem opens a Redmine ticket with the run's link, when Redmine is configured, as Cookie's ticket button does. Optional.

---

## 8. Seeing it

### 8.1 *Operations → Checklists*

| Tab | What |
|---|---|
| **Today** | *For you*: your runs today, with their state and deadline, and *Fill*. *Everyone*: every occurrence of today, with who it's for, its state, who filled it and when. *Start a checklist*: the checklists you may start, searchable |
| **Checklists** | The list: name, owner, assignments, last run and its state, links, sortable and searchable. *New*, *Import from a page* |
| **Runs** | Every run: checklist, assignment, occurrence, who, started, completed, duration, state, problems. Filtered by checklist, assignment, person, state and dates (in the URL), with CSV |
| **Log** | The shift log (§8.3) |
| **Settings** | *Manage*: defaults for new assignments (deadline, reminder, escalation, the sensor's host and level), and how long runs are kept (§10.3) |

### 8.2 A checklist's page

- **Overview:**
  - the sections and items, read only;
  - the description;
  - its links;
  - its assignments, each with its next occurrence, its last run and its sensor;
  - *Start*, *Edit*, *Duplicate*, *Print*.
- **Runs:**
  - its runs, as on the *Runs* tab;
  - **a calendar:** a month per row, a cell per occurrence (green done, amber late or with problems, red missed, grey skipped). *Morning* and *Evening* show as two rows, so a forgotten evening is seen at a glance;
  - **each item's history:** a *Value* item as a small line chart with its range, a *Check* item as a row of outcomes.
- **History:** the revisions (§4.2) and the audit log.

### 8.3 The shift log

- **The *Log* tab is a day per row:**
  - the day's responsible (from the plan);
  - that day's runs in time order, with who, the times, the state and the problems;
  - **the handover notes**, written in full.
  - It is filterable by dates, checklist and person, and printable, with CSV.
- **The handover:**
  - The last completed run's handover note of the same chain shows at the top of the next run. The *Evening check*'s note comes first in the next working day's *Morning check*, so the morning's responsible reads what the evening's left.
  - An assignment can name the assignment it continues from. By default, a day's-responsible assignment continues from the previous one of the same checklist and, for the first run of the day, from the previous working day's last run.
- **The availability plan's row** of each day shows the day's runs of day's-responsible assignments as small marks (done, late, problems, missed, open), with a link to the run. The plan's own day comment and day notes stay what they are: planning, not a log (§16, question 11).
- **The plan's *Status* tab** gains *Checklists done*: per person, the day's-responsible runs done, late and missed against their days as the responsible.

### 8.4 Elsewhere

- **The dashboard:**
  - **For the assignee:** a line at the top while a run of theirs is open: *Your morning check is due at 09:00 · Fill*.
  - **For everyone with *Checklists: View*:** missed runs count in the summary's problems through their sensors, as before.
- **Cookie's per-person summary** (*Needs you*) lists the open runs and the handover note waiting.
- **Boards:** a new element ***Checklists today***: today's occurrences with their state, who and when, chosen per checklist or assignment. It needs *Checklists: View*.
- **The search** finds checklists (§4.4) and runs by the checklist's name and date.

---

## 9. Cookie and MCP

- **Read tools,** for MCP and Cookie (`ForCookie`), with *Checklists: View*:
  - `checklists_list`;
  - `checklist_get`: sections, items, links, assignments;
  - `checklists_today`;
  - `checklist_runs_list`: filters as the *Runs* tab;
  - `checklist_run_get`;
  - `checklist_log`: the shift log for dates.
- **So Cookie can answer** "was yesterday's evening check done, and what did it say?". It can mention open runs in its summaries, and take the handover into account when it judges the morning's problems.
- **Write tools,** MCP only, with *Checklists: Edit*:
  - `checklist_create`, `checklist_update` (sections and items), `checklist_link`, `checklist_unlink`;
  - `checklist_assignment_set`, `checklist_assignment_remove`.
  - This is the same pattern as responsibilities: what *Edit* changes on the page can be changed over MCP. Nothing at *Manage* level.
- **No tool starts, ticks or completes a run,** for MCP or Cookie. A checklist's value is that a person looked; an AI or a script ticking it would defeat that (§16, question 7). Cookie only reads.
- **Texts from runs** (notes, handover notes, *Text* answers) are wrapped as untrusted text, as everything people write is (docs/mcp-plan.md §6).

---

## 10. Rights, audit and keeping

### 10.1 Rights

- **A new rights area, *Checklists*:**

| Level | Allows |
|---|---|
| **View** | Checklists, their assignments, runs, the log, the history, the board element |
| **Run** | View, plus starting checklists and filling them out, any run |
| **Edit** | Run, plus creating and changing checklists and assignments, links, import, skipping an occurrence |
| **Manage** | Edit, plus archiving and deleting, reopening completed runs, deleting a run, the settings |

- **The assignee of a run** sees and fills that run, and sees *Today* with their own runs, without any right. Everyone in the availability plan may then fill the morning check, as everyone in the plan edits their own column without a right (`inPlan`). The menu shows *Checklists* to them (§3).
- **The migration grants the area to nobody,** as new areas are. Admins have it all. The dev seed gives *Run* to its users.
- **Cookie's group gets *View*** if the admin grants it. MCP tokens follow their user's levels and the read-only cap.

### 10.2 Audit

- **Recorded, in a category *Checklists*:**
  - checklists created, changed (with the revision), archived and deleted;
  - links;
  - assignments created, changed and removed;
  - an occurrence skipped by hand;
  - a run completed, reopened (with the reason), cancelled and deleted;
  - the settings.
- **Not recorded in the audit log:** each tick. The run itself records who ticked what and when, and is the record of the fill-out; the audit log would only repeat it.

### 10.3 Keeping

- **Runs are kept for good** by default: a shift log is a record. `Checklists__KeepRunsYears` (0 = for good) deletes older runs, with their files, every night.
- **Archived checklists keep their runs.** Deleting a checklist is only possible while it has none.

---

## 11. Data

| Table | Holds |
|---|---|
| `checklists` | Name (unique by normalised name), summary, description (Markdown, plain text and revision like a KB page), owner, colour, archived, the current revision, created and changed. `[Audited]` |
| `checklist_revisions` | Checklist, number, content (jsonb: sections with key, title and help; items with key, section, text, help, help page, kind, required, N/A allowed, unit, range, photo), created by and when. Never changed |
| `checklist_links` | Checklist, and exactly one of page, host, location or responsibility (a check constraint, as `responsibility_links` has) |
| `checklist_assignments` | Checklist, name, on, assigned to (kind and id), stand-in, schedule (jsonb), deadline, window, reminder and escalation minutes, *also on closed days*, continues from, the sensor's level, host and id. `[Audited]` |
| `checklist_runs` | Checklist, revision, assignment (null when needed), occurrence (date and key; unique with the assignment), opens, due, window end, the assignee (and as what: responsible, fallback …), state, started and completed (when and by whom), late, the handover note, a note, the host or location it was started from, reopened (when, by whom, why). `[NotAudited]`: the run is its own record (§10.2) |
| `checklist_run_items` | Run, item key, outcome (done, N/A, problem, or none), value, the one-line comment, by whom and when. Unique on (run, item key) |
| `file_uses` | Gains `ChecklistRunId` (§5.4) |
| `checklist_settings` | One row (jsonb): the defaults and the sensor's default host |

---

## 12. API

| | Right |
|---|---|
| `GET /api/v1/checklists`, `GET /checklists/{id}`, `GET /checklists/{id}/revisions` | View |
| `POST /checklists`, `PUT /checklists/{id}`, `POST /checklists/{id}/duplicate`, `POST /checklists/import {pageId}` | Edit |
| `POST /checklists/{id}/archive`, `DELETE /checklists/{id}` | Manage |
| `PUT /checklists/{id}/links` | Edit |
| `GET /checklists/linked?page=\|host=\|location=\|responsibility=` | View, or the linked object's own right for the panels |
| `GET`/`POST`/`PUT`/`DELETE /checklists/{id}/assignments…` | View / Edit |
| `POST /checklists/assignments/{id}/skip {occurrence, reason}` | Edit |
| `GET /checklists/today` | Signed in: one's own runs; with View, everyone's |
| `GET /checklists/runs?…` (also `?format=csv`) | View |
| `POST /checklists/{id}/runs {hostId?, locationId?}` | Run |
| `GET /checklists/runs/{runId}` | View, or its assignee |
| `PUT /checklists/runs/{runId}/items/{key} {outcome, value, comment}` | Run, or its assignee |
| `POST /checklists/runs/{runId}/complete {handoverNote, note}`, `…/files` | Run, or its assignee |
| `POST /checklists/runs/{runId}/cancel {reason}` | Run (on-demand runs) |
| `POST /checklists/runs/{runId}/reopen {reason}`, `DELETE /checklists/runs/{runId}` | Manage |
| `GET /checklists/log?from&to` (also CSV) | View |
| `GET`/`PUT /checklists/settings` | View / Manage |

- **Every write is audited** (`[Audit]`), except item changes, which the run records (`[NotAudited("the run records every tick with who and when")]`).
- **Every endpoint is in `EndpointAuditTests`' matrix.**

---

## 13. The web UI

- **Routes:**
  - `/operations/checklists/:tab(today|checklists|runs|log|settings)?`;
  - `/operations/checklists/:id` with *Overview*, *Runs* and *History*;
  - `/operations/checklists/:id/edit`;
  - `/operations/checklists/runs/:runId`.
- **Moved:** `/operations/availability…` and `/operations/responsibilities…`, with redirects from `/admin/…` (§3).
- **New pieces:**
  - `ChecklistEditor` (sections and items, dragging, the item fields, the preview);
  - `RunView` (filling, phone first);
  - `RunItem`;
  - `CompleteRunDialog`;
  - `ChecklistCalendar`;
  - `ItemHistory`;
  - `ShiftLog`;
  - `ChecklistsPanel`, for KB pages, hosts, locations and responsibilities;
  - `TodayLine` on the dashboard;
  - the plan's day marks;
  - the board element `ChecklistsToday`.
- **The run page fits a phone:** large checkboxes, sticky progress and *Complete…*, and no table wider than the screen. The e2e *pages fit a phone* test covers it.
- **The *Documentation* page** gets a *Checklists* section, and the status codes list the four pairs.

---

## 14. Order of work

| Step | What | Release |
|---|---|---|
| 1 | **The *Operations* group:** the drawer, the new paths, the redirects, breadcrumbs, texts, tests | 1.32.0 |
| 2 | **Checklists and runs when needed:** the editor, revisions, links and panels, import from a page, filling, completing, the run's states, the *Checklists* and *Runs* tabs, a checklist's page, printing, the rights area, audit | 1.32.0 |
| 3 | **Assignments:** who and when, the scheduler, *Today*, the reminders and escalation, the shift log and the handover, the plan's marks and *Status* column, the dashboard line | 1.32.0 |
| 4 | **The rest:** the sensors and their codes, the calendar and item history, photos, the board element, Cookie and MCP, the knowledge map, the search | 1.32.0, or 1.33.0 if it should go out sooner without them |

- **Step 1 stands alone,** and could go out first as 1.31.1. It moves pages, not data.
- **Steps 2 and 3** are the request. Step 4 is what makes it part of the rest of PNMT.

---

## 15. Tests

- **Schedules** (with fake clocks on whole seconds, in several `PNMTD_TEST_TZ` zones):
  - the start and end of the working day with split periods and offsets;
  - a holiday's own hours, and closed days;
  - *also on closed days*;
  - weekly, monthly, *last* and *first working day*;
  - daylight saving changes;
  - one run per occurrence across a restart;
  - an assignment changed with runs waiting.
- **Who:**
  - the day's responsible through every step of the chain, and a plan change before the run opens;
  - a responsibility's escalation order;
  - a group's working members;
  - the stand-in;
  - nobody.
- **Runs:**
  - every outcome, and N/A without a reason refused;
  - values out of range;
  - required items blocking *Complete*;
  - two people ticking one run;
  - late, missed, then completed late;
  - reopen, cancel and skip, with their rights;
  - the assignee without rights, and someone else without rights refused;
  - revisions: an open run keeps its revision.
- **Reminders and escalation:**
  - each kind at its time, and outside working hours;
  - escalation step by step;
  - the person's choice off;
  - the daily limit.
- **The sensor:**
  - each code and its twin;
  - acknowledging;
  - the host chosen;
  - not editable by hand;
  - no reports accepted.
- **Import:** a page's headings and task lists, nested lists, and a page without task lists refused.
- **The handover:** the evening's note at the next working day's morning, over a weekend and a holiday.
- **The menu:** `navigation.test.ts` with *Operations*, and the redirects with their tabs and ids.
- **e2e:**
  - a checklist made, imported from a page and printed;
  - the morning check filled on a phone viewport, with a value, N/A, a problem and a photo, then completed with a handover note;
  - the evening's note shown the next morning;
  - the calendar;
  - the log;
  - a viewer's view;
  - the assignee without rights;
  - the old paths redirecting.
- **Guards:**
  - the endpoint matrix;
  - no MCP tool fills a run;
  - the run page wider than a phone fails.

---

## 16. Decisions (the review, 2026-11-29)

| # | Question | Decided |
|---|---|---|
| 1 | The group's name | ***Operations*** (§3) |
| 2 | The paths | **Moved to `/operations/…`,** with redirects from `/admin/…` (§3) |
| 3 | Kinds of items | **As proposed:** *Check*, *Value*, *Text*. **Every item can also get a one-line comment** in a run (§5.2) |
| 4 | Who may tick the responsible's run | **As proposed:** the assignee and anyone with *Checklists: Run*; each tick names its person (§5.2) |
| 5 | Escalation | **As proposed:** the next one in the chain 30 minutes after the deadline, and the sensor for the team (§7) |
| 6 | Closed days | **As proposed:** no run, unless *also on closed days* (§6.2) |
| 7 | Cookie and MCP filling runs | **As proposed: never.** They read; MCP edits checklists and assignments (§9) |
| 8 | Photos | **In this release** (§5.4) |
| 9 | Keeping runs | **For good** by default, `Checklists__KeepRunsYears` (§10.3) |
| 10 | The sensor | **On by default** for scheduled assignments, at *Warning* (§7.2) |
| 11 | The plan's day notes and the shift log | **Apart** (§8.3) |
| 12 | Completing late | **Allowed,** marked *completed late*, the sensor OK again (§5.2) |

---

## 17. Later, not in this plan

- **Checklists started by an event:** a sensor failing (*UPS on battery: the outage checklist*), a new host (*Server installation*), a Redmine ticket of a tracker.
- **Sign-off:** a second person confirms a run (*four eyes* for restore tests).
- **Conditional items:** shown only when an earlier answer says so.
- **Offline filling** in a server room without a connection.
- **Checklists per location in bulk:** one assignment over every location of a kind.

---

## 18. Documents to update

- **`docs/features.md`:**
  - a section *Checklists*;
  - *The availability plan* and *Responsibilities* under *Operations* (and their "*Admin →*" texts);
  - *Users and rights*: the *Checklists* area.
- **README:** a line for checklists in the features list.
- **`deploy/README.md`:**
  - `Checklists__KeepRunsYears`;
  - the new paths, and that the old ones redirect.
- **`docs/availability-extensions-plan.md` and `docs/responsibilities-plan.md`:** a note on the move to *Operations*.
- **`docs/menu-proposal.md`:** the *Operations* group.
- **`docs/checklist-shift-log-protocol.md`:** points to this plan.
- **The release notes of 1.32.**

---

## 19. As built

**Built on 2026-11-29**, steps 1 to 4, from `9418af2` (the seed: this plan, the tables, the rights area, the sensor type) to `8ac4ef6`
(the parts made one feature). **Released in 1.32.0.** Where the code differs from the sections above, this section is right; the rest is as planned.

### The menu (§3)

- **As planned.** `moved()` in `router/index.ts` redirects every `/admin/availability…` and `/admin/responsibilities…` path to its
  `/operations/…` route, with its tab or id, query and hash (`router/moved.test.ts`, `e2e/operations.spec.ts`).
- ***Checklists* in the drawer** needs *Checklists: View*, or a run of one's own today that isn't skipped or cancelled (`checklistRun`
  in `navigation.ts`; `AppLayout` asks `GET /checklists/today?mine=true` of those without *View*).
- MCP's links (`ctx.Link("operations/…")`) and the e-mails' links use the new paths.

### Checklists (§4)

- **Limits** (`ChecklistRules`): a name of 1 to 100 characters, unique regardless of case; a one-line summary; 1 to 30 sections and at
  most 200 items; a section title of 100 characters, its help 2,000; an item's text 200, its help 4,000, a unit 20; at most 50 links.
- **Keys** are `s1`, `i1` and so on. A new section or item gets the number after every key the checklist ever had, so no key is
  used twice.
- **Revisions:** a save that changes anything, a field included, makes one; a save that changes nothing makes none. **The revision's
  number is the edit-conflict token:** a save from an older one is 409 `edit_conflict`. A description that looks like it holds
  credentials asks first, as a location's value does.
- **A waiting run takes the current revision when it opens,** not when it is made.
- **A value's range** includes both ends. A value takes a comma or a point for its decimals.
- ***Duplicate*** copies the links too, as "… (copy)".
- ***Import from a page*** (Markdig, `ChecklistImport`) needs *Knowledge base: View* as well as *Edit*.
  - Text under a heading before its first item is the section's help, and headings without items are left out.
  - Items before the first heading go into a section *Tasks*. Nested task items follow their parent.
  - The description links the page. A page without a task list is 422 `no_task_list`.
- ***Archive*** is undone with *Restore* (`POST …/archive {archived: false}`). An archived checklist is left out of *Start*, the panels
  and the search. Its waiting runs go; open ones go on.
- ***Print*** is a print layout (`ChecklistPrint`, `@media print`) on a checklist's page and on a run's.
- **The panels** read with *Checklists: View* or the object's own *View*. *Start* needs *Run*. *Import from this page* needs *Edit* and
  *Knowledge base: View*, and shows only on a page with a task list.
- **A responsibility's panel** lists the checklists that link it and, below them, the assignments that go to it, with their schedules.

### Runs (§5)

- ***Open*, *In progress* and *Missed* runs can be filled.** A waiting run can't yet (409 `run_closed`).
- **The comment** is one line of at most 200 characters, on every item. N/A's reason is the comment, and a problem marked by hand
  needs one. A value out of range is saved as a problem without one; *Complete…* then asks for it.
- ***Complete…*** is also blocked by a problem without a note and by a missing required photo (on an item done or with a problem;
  N/A needs none). The handover note and the run's note are at most 2,000 characters each.
- ***Late*** is a flag, not a state: completed after the deadline, or completed once missed. Such a run is *Done* (or *Done with
  problems*) and late; there is no state *completed late*.
- **Starting when needed** (*Run*) makes an open run that is the starter's. The first tick of a run without an assignee makes it the
  ticker's.
- ***Reopen…*** (*Manage*, a reason of 1 to 500 characters) puts the run back in progress and clears its completion and *late*.
- ***Delete run…*** (*Manage*) asks for a confirmation, not a reason. Its files that nothing else uses go the cleanup's way.
- ***Cancel run…*** (*Run*, a reason) is for open or in-progress runs when needed. An assignment's run is skipped instead (*Edit*):
  409 `not_on_demand`.
- **Photos and files** (§5.4):
  - An item's photo is an image (PNG, JPEG, GIF or WebP; `ImageCheck` refuses HEIC) of at most `KnowledgeBase__MaxImageBytes`
    (2 MB), as a page's images are, and counts towards `KnowledgeBase__UploadsPerHour`. Other files go on the run, under *Photos and
    files*.
  - **The browser redraws a photo before it goes up:** at most 2,048 px on its long side, JPEG at 0.85, turned by its EXIF
    orientation, so a phone's full-size photo fits the 2 MB. A small image without metadata goes up as it is. A format the browser
    can't read (HEIC on most) is refused with a plain message.
  - A run's file can't be deleted under *Admin → Knowledge base → Files* (409 `checklist_run_file`), only on the run.

### Assignments (§6)

- **At most 20 per checklist,** each with a name of 1 to 60 characters, unique on its checklist, and a switch *Enabled*.
- **The chain** names each person once and leaves out the inactive. **The stand-in comes last in every chain:** it is the assignee
  when nobody else is, and otherwise the last one escalated to. *Anyone* has no stand-in.
  - A responsibility's chain is `EscalationOrder`.
  - A group's is its members who work that day, or all of them on a closed day (for *also on closed days*).
- **A group's run** is the group's (`AssigneeGroupId`). It names a person only when one member works that day.
- **Schedules:**
  - offsets of 0 to 720 minutes;
  - *End of the working day* opens at the last period's end minus the offset, never before the first period's start. Its offset is
    60 in the editor and over MCP, and 0 when the API is sent none;
  - *At a time* takes at least one weekday, *Weekly* exactly one;
  - *Monthly* takes a day from 1 to 28, -1 for the last day, or 0 for the first working day;
  - **at most one occurrence a day,** keyed by its date.
- **The deadline:** minutes after opening (at least 1), or the end of the working day. When the day's work ends before the run opens,
  or the day is closed, it is midnight.
- **The window** ends at the occurrence's local midnight, or at the deadline if that is later (§6.2 said at the next occurrence or the
  end of the day, whichever comes first).
- **The scheduler** (`ChecklistScheduler`, timed by `ChecklistSchedulerTask`) keeps **today's and tomorrow's** runs in every round,
  instead of making the next day's at midnight. Its first round is 20 s after the start. A changed assignment is synced at once
  (`SyncAsync`), and its waiting runs follow it and the plan's hours.
- **Skipping by hand** (*Edit*, a reason of 1 to 500 characters) takes today or a day up to 400 days ahead that has an occurrence,
  with a waiting or open run. A closed day is 409 `closed_day`, a finished run 409 `run_finished`.

### Reminders and the sensor (§7)

- **The kinds** are `checklist.opens`, `checklist.due`, `checklist.overdue` and `checklist.problem`.
  - **The first three need no right** (`Level.None`). They are offered to admins, to anyone with a *Checklists* level, to everyone in
    the plan, and to anyone a run was for (`UserNotifications.ConcernedAsync`).
  - **The problem kind needs *Checklists: View*:** an owner without it isn't told.
- **They go out at once** (`UserNotice.Immediate`), not after the batch minutes. The daily limit still counts them.
- **The assignee is resolved again** at the reminder and at the deadline, until someone started the run.
- **Escalation** sends `checklist.overdue` again, to the next one in the chain, at the deadline plus 1, 2, 3 … times the assignment's
  escalation minutes, one step a round. Each step waits for working hours, unless the assignment runs on closed days too. After the
  last step nothing more goes out: the sensor tells the team.
- **A run whose window ended more than an hour before the scheduler saw it** (PNMTD was down) gets no deadline e-mail.
- **The sensor:**
  - **A third level, *Off*:** no sensor. A sensor exists while the assignment is enabled and scheduled, its level isn't *Off*, and
    its checklist isn't archived; otherwise it is removed.
  - **Its host** is the assignment's, else the default of *Settings*, else the host *PNMT*. It is named *Checklist: {checklist} ·
    {assignment}*, and follows the assignment's name and host.
  - **One event per state and run** (`SensorKey`), so an acknowledgement stays until the next state.
  - **What counts:** *missed* lasts until a later run is done or overdue. An open run before its deadline leaves the last state
    standing. Waiting, skipped and cancelled runs don't count.
  - **The guards:** `/event` (GET and POST) answers 409 `checklist_sensor`; the sensor's type can't be changed; deleting it is 409
    (turn the assignment's sensor off instead).

### Seeing it (§8)

- **The tabs** (§8.1): *Today* for everyone signed in (one's own runs, and a group's one is in). *Checklists*, *Runs* and *Log* need
  *View*. *Settings* reads with *View* and changes with *Manage*; it shows `Checklists__KeepRunsYears` read-only.
- **A checklist's page** (§8.2) has its tabs as a query, `?tab=runs` and `?tab=history`.
- **The *Runs* tab** shows the calendar (`ChecklistCalendar`, `GET /checklists/{id}/calendar`), then the runs, then each item's
  history (`ItemHistoryList`, `GET …/items/history`).
- **The shift log** (§8.3):
  - the last 7 days by default, at most 92 days a request (31 over MCP);
  - filtered by checklist and by person (the assignee, the starter or the completer);
  - its CSV is `GET /checklists/log/export.csv`.
- **The handover** is the last completed run before this one:
  - of the assignment it continues from;
  - else, for a day's-responsible assignment, **of any day's-responsible assignment, of any checklist** (§8.3 said of the same
    checklist);
  - else of its own assignment.
  - It shows without a note too, with its problems counted.
- **The plan's marks and *Checklists done*** come from `GET /checklists/plan-marks` and `plan-status`, for whoever sees the plan or has
  *View*.
- **Cookie's *Needs you*** (§8.4) has at most three lines, each linking its run.
- **The search** finds checklists by name or summary, then by an item's text, and runs by their checklist's name and their day: `morning 28.11.`, `2026-11-28`, `yesterday`.
- **The board element** is chosen per checklist or assignment, none meaning all. Adding it needs *Checklists: View*.

### Cookie and MCP (§9)

- **As planned.** `checklist_log` takes at most 31 days. `ChecklistAccess.MayFill` refuses every MCP principal, whatever its rights.
- **The write tools use the page's services** (`ChecklistService`, `ChecklistAssignmentService`, with `ChecklistSchedule`), so they
  check as the editor does: every save makes a revision, a key the checklist never had is refused, invalid content is
  `validation_failed`, and an assignment's name taken on its checklist is a validation error.

### Rights, audit and keeping (§10)

- **Rights** (§10.1) as planned. *Import* also needs *Knowledge base: View*. The dev seed gives *Operators* *Run*.
- **A run's person, or any member of its group** (`AssigneeGroupId`), sees and fills it without a right. `ChecklistAccess` is the one
  rule for the run page, ticking, files, the handover, *Today*, the menu and Cookie's *Needs you*.
- **Audit** (§10.2), category *Checklists*:
  - for checklists: `ChecklistCreated`, `ChecklistImported`, `ChecklistChanged` (with the revision), `ChecklistArchived`,
    `ChecklistUnarchived`, `ChecklistDeleted`, `ChecklistLinked`, `ChecklistUnlinked`;
  - for assignments: `ChecklistAssignmentCreated`, `…Changed`, `…Removed`, `ChecklistOccurrenceSkipped`;
  - for runs: `ChecklistRunStarted` (when needed), `…Completed`, `…Reopened`, `…Cancelled`, `…Deleted`, `ChecklistRunFileAdded`,
    `…FileRemoved`;
  - `ChecklistSettingsChanged`.
  - The scheduler's openings and missed runs are in the runs, not in the audit log.
- **Keeping** (§10.3): `Checklists__KeepRunsYears` (0, for good, by default; in `deploy/.env.example`). `ChecklistKeeping` runs
  nightly from the scheduler's task, deletes older runs and releases their files (`FileUses.ReleaseAsync`), with one audit entry.

### Data, API and web UI (§11 to §13)

- **Migrations:** `Checklists` (the seed's tables), `ChecklistsAssignments` and `ChecklistsCore`.
- **Columns the plan didn't name:** `checklist_runs.AssigneeGroupId` and `RemindersSent`, `checklist_assignments.SensorKey`, and
  `checklist_run_items.PhotoFileId`. `checklist_settings` holds the defaults; the keeping is in `.env`.
- **The CSVs** are `GET /checklists/runs/export.csv` and `GET /checklists/log/export.csv`, not `?format=csv`.
- **Endpoints the table doesn't list:**
  - with *View*: `GET /checklists/{id}/calendar`, `…/items/history`, `…/items/{key}/history`, `GET /checklists/people`;
  - with *Edit*: `GET /checklists/targets`, `/checklists/responsibilities`, `/checklists/assignments/options`;
  - with *View* or as the run's assignee (a group's members too): `GET /checklists/runs/{runId}/handover`;
  - for the plan's audience or *View*: `GET /checklists/plan-marks`, `/checklists/plan-status`;
  - with the run's rights: `GET` and `DELETE /checklists/runs/{runId}/files/{fileId}…`.
- **The run endpoints without `[RequireRight]`** check in code (`ChecklistAccess`), and `EndpointAuditTests` lists them so.
- **Routes:** `/operations/checklists/new` makes a new checklist.

### Not built

- ***Make a ticket…*** from a problem (§7.3, optional).

### Known

- **A reopened run completed with problems again** sends its owner the problem e-mail again.
- **The credential warning on help texts** counts its line numbers over all help texts joined.

### Documents (§18)

- **Updated:** `docs/features.md` (*Checklists*, *Operations*, *Users and rights*), the README's features, `deploy/README.md`
  (*Checklists*, the people's e-mails, *Operations → Availability plan*), and the notes on the move in
  `docs/availability-extensions-plan.md`, `docs/responsibilities-plan.md` and `docs/menu-proposal.md`.
- **Not touched:** `docs/checklist-shift-log-protocol.md`, the owner's stub, so it doesn't point here yet. The release notes come with
  the release.
