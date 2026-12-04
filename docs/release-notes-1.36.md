# PNMT 1.36: folders and books in the knowledge base

## What's new

### Folders and books, when you want them

- **Two switches in *Admin → Knowledge base → Settings*:** *Enable folders* and *Enable books*. Both are off: until you turn
  one on, the knowledge base is the list it was.
- **Folders:** a column on the left with the folders, each with one level of subfolders and a colour tab if you give it one.
  Select a folder and the pages in it are beside it.
- **Books:** each with folders of its own, chosen at the top of the column. *All books* shows every folder. A new book comes
  with its first folder, *General*.
- **An article opens beside its list.** The folders and the list stay as they were; going from one page to the next keeps the
  one you read until the next is there.
- **Search always looks everywhere,** in every book and folder, and shows each page's folder. Clearing it brings back the
  folder you were in.
- **Moving pages:**
  - drag a page onto a folder, or while dragging onto a book (its first folder);
  - or pick a folder in *About this page*, with a search over every folder's full path.
- **Moving folders:** drag a folder onto another top-level folder, or onto a book. *Edit folder* names it, colours it and
  moves it too.
- ***Add page*** creates the page in the folder you are in.
- **Turning a switch off keeps everything:** every page stays in its folder, and is back there when you turn it on again.
- **Rights:** everyone who reads the knowledge base browses it; *Knowledge base: Edit* moves pages; *Manage* changes the
  settings, the books and the folders.

### Smaller changes

- **The search field takes the whole first line,** with the order and the filters below it.
- **The recent changes start folded** on every visit; open them for that visit with a click.

## 1.36.1

- **Knowledge base in the crumbs goes back to the list you came from.** Beside the list (folders or books on), it keeps the
  book, the folder and the filters, as *Articles* does on a phone.
- **A page dropped on its own folder** no longer counts as a move.
- **The audit shows folder paths for moved pages,** e.g. *KB-12 moved from Handbook / On call to Handbook / General*, and a
  repeated move says the page is already there. **A folder moved to another book** lists its subfolders in the same entry.
- **A search without words or tags** (only punctuation, for example) no longer lists every page of every book: the list keeps
  its book and folder.
- **Updating from 1.36.0** requires only `./update.sh --tag v1.36.1` in the `deploy/` folder.

## Updating from 1.35

In the `deploy/` folder, run `git pull`, then `./update.sh --tag v1.36.1`. It takes a backup first.

- **One migration:** the settings, the books and the folders, with the default book and its first folder, and a folder on every
  page. **Every existing page goes into that first folder,** and both switches are off: nothing changes until you turn one on.
  It took under half a second for 300 pages.
- **The agents are unchanged.**
- **Two new audit events,** `KbNavigationChanged` and `KbPageMoved`, and new endpoints under `/api/v1/kb`: `navigation`,
  `settings`, `books`, `folders` and `pages/{id}/folder`. Pages and lists carry their `folderId` and `folderPath`, and a new page
  takes an optional `folderId`.
- **Pages created by MCP or from a git repository** go into the first folder of the default book, as before the update.
