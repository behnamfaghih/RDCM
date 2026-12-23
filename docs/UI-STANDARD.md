# RDPlex interface standard

Every window, dialog and page follows this. It is based on Microsoft's [Windows 11 design guidance](https://learn.microsoft.com/windows/apps/design/) and on the tokens in `Themes/Colors.xaml` and `Themes/Controls.xaml`. The reasons behind the direction are in [UI-UX-DESIGN.md](UI-UX-DESIGN.md); where the two differ, this page is right.

**Fewer, calmer elements.** A light grey window, white cards, thin borders and one blue accent. Hierarchy comes from size and space, not from more boxes and lines.

## Space and size

- Spacing goes in steps of 4: **4** between an icon and its button's edge, **8** from a label to its field and between buttons, **4** between setting rows and between a card and the rows under it, **12** between other cards, **16** between fields, **20** to **24** inside a card, **24** at the edge of a dialog and between blocks, **32** at the edge of Home.
- Fields and buttons are **36** high (**32** in a toolbar), and a button in a dialog is at least **96** wide. A settings row is at least **68**, a list row **52** (**40** when compact), a row in a side list **36**, the tab strip **44**. Three exceptions: a page in a dialog's page list is **40**, a group beside a session **32**, and a row with two lines is as high as its lines need.
- Corners: **6** on controls, **8** on cards and popups.

## Type

| Use | Size | Style |
|---|---|---|
| Page title (Home, welcome) | 28 | `DisplayText` |
| Dialog title, failure title | 22 | `TitleText` |
| Section | 18 | `SubtitleText` |
| Heading of a list or a card inside a page | 14 semibold | `BodyStrongText` |
| Text, fields, buttons | 14 | `BodyText` |
| Supporting text | 12 | `CaptionText`, `FieldHintText` |

Segoe UI Variable, or Segoe UI where Windows doesn't have it. Sizes are `DynamicResource`, because they follow **Text size** in Windows' accessibility settings and dialogs grow with them. Never write a size or a colour into a window.

## Forms

- The label is above its field, always. Short related fields share a row.
- Help is one short line under the field. Anything longer is a tooltip.
- A setting is a row: name, one short line, and the control at the right. On or off is a switch; two or three choices are a segmented control; more are a list. The environments are segments too: they are short words, and their colours help to find them.
- Tags are chips inside their field.
- A field that may stay empty says so in the field: "Optional, e.g. DOMAIN\user".
- An example in an empty field starts with "e.g.", so it doesn't look like a value. A value that's used when the field stays empty stands alone, as "3389" does. When empty means something else, the field says that: "Any group" in a filter, "Keep current" when several connections are edited together.
- When a choice can also be left out, as in a template, leaving it out is called "Not set", not "Default" or "None". Settings that can only be left out together have one check box above them; while it's off, they can't be used.
- A setting that can't be used is faint as a whole: its icon, name, line and control. A setting that belongs to an address waits for it: without an RD Gateway its two switches are faint, and they keep what was set.
- An error is under its field, in words, and says how to put it right. Its page is opened, and every page with a problem is marked.

## Buttons

- **One filled button on a screen:** the thing most people came to do. On Home that's **New connection**; **Connect** is on the row itself, outlined. A question about something risky fills none, and neither does a window that is only read: its **Close** is an ordinary button. A message with one button may fill it. The connection editor fills **Save and connect** and has a plain **Save** beside it, for a new connection and an existing one: most people open it on their way to that computer.
- When a check has found the reason, the filled button follows it: a computer name that isn't found makes **Edit connection** the next step, not **Try again**.
- A dialog has one footer: one row, one height, 8 between buttons, at the right. Cancel comes first and the main action last. The footer never wraps, stretches or scrolls.
- A button that acts on a list, or on the item chosen in it, is with the list, not in the footer. The one thing the dialog is for, such as opening the chosen view, is the footer's main button.
- A command in a menu may have one caption line under it for a fact that helps to decide, such as when the last backup was made. Its help text says the same.
- When a toolbar's or a list's actions don't fit, the least used go into a **More** menu. They never go onto a second row.
- When a row of a list gets narrow, its details go under the name. The name has its line to itself and is the last thing to be cut.
- A compact row is one line: the name first, then the whole environment, and the address only when all of it fits.
- The two or three buttons of a message in a page, such as a session that isn't connected, stand in one row or, when they don't all fit, all below each other at one width. Never some of each. A dialog's footer always fits.
- With Windows' largest text a pane may give up words that its icons and tooltips also say, and put a second line under the first. It never cuts a name to keep a detail.
- A page about a session keeps every action in view on a small screen: its gaps get smaller first, and in a very low window the title is `SubtitleText` and the buttons come before the details.
- A tab that is short of room leaves out the middle of its name, not the end: names that belong together often differ only in their last word. The tooltip has it whole.
- What can be done with several chosen rows stands above the list, beside their number, and those rows offer nothing for one of them alone.
- The close button of a tab that isn't chosen or pointed at gives its place to the name.
- A detail in one line, such as an address after a name, is whole or it isn't there. Half an address names no computer.
- An icon alone needs a tooltip and an accessible name, and has to be one people know. If in doubt, use the word. A session's toolbar has the words **Display** and **Release keyboard** beside their icons for as long as the session's whole name fits as well.
- The accessible name of a button with words contains those words, so that voice control finds it by what it shows.

## Dialogs

- A dialog keeps one size on all its pages, and opens wholly inside one monitor's work area, over the window that opened it (`WindowPlacer`).
- Nothing scrolls at the default size at 100% to 175%, except a list whose length isn't known. On a small screen or with large text only the content scrolls; the title and the footer stay.
- When the work area is less than 640 high, as on a 1920 × 1080 laptop at 175%, a dialog gives up space around its content before anything scrolls (`DialogSpacing`): **12** instead of 20 above the title and 16 in the footer, **16** instead of 20 inside a card, and setting rows of **60** instead of 68. A question or a message, which always fits, does so only in its footer. Text, fields and buttons keep their size.
- A dialog about one connection, or about the chosen ones, names them: "4 connections: Web 01, Web 02 and 2 more", with all the names in the tooltip.
- Esc cancels. Enter runs the main action, except in the connection editor: there it saves, as it always has, and Ctrl+Enter saves and connects. Focus starts on the first thing to fill in, or on the safe choice of a warning. Enter in the connection list's search box connects only to a row that is on screen, and only when it is the one left.
- One size per kind: a question 440–480 wide, a short task 480–520, a list or a result 600–780, pages 820–964, the shortcut reference 1060.

## Colour

- Blue is for the one main action, selection and focus, for an action in words without a border or icon (**Copy details**), and for the dot beside "Development".
- A red, amber or purple dot names an environment (Production, Staging, Test) and nothing else. Development's dot is blue. **The word is always beside the colour.**
- A session of a Production connection also has a thin red line above it. The word is in its toolbar, and High Contrast has only the word.
- No environment is no colour: "None" and "Not set" have no dot.
- A favourite has the same star in every list, also in Go to….
- A problem has a warning sign as well as its colour, and the sign is only for a problem. Nothing is told by colour alone. The ring of a session that is connecting is blue because it moves, not because it means Development.
- A field or button that can't be used has a fainter border and text, its hint included; in High Contrast both are Windows' own colour for that.
- High Contrast has no fills or tints, so what they show elsewhere gets an outline there: a tag, the groups beside a session, an action in words without an icon. The field with the cursor has an edge of 2 in the selection's colour all round, an action in words and the tile of an editor have the text's colour, and selected text has Windows' own pair of colours.
- High Contrast uses Windows' own colours, and Windows' own title bar. Everything in a chosen row uses the selection's pair of colours: a template that paints the selection sets `UiAssist.IsOnSelection` on the part that holds the content. The command or choice that the keyboard is on, in a menu or a drop-down list, is drawn the same way, because the hover colour can be the window's own.

## Icons

Segoe Fluent Icons (Segoe MDL2 Assets on Windows 10), 16 px, in the colour of the text beside them and drawn without ClearType, whose coloured edges would change their colour. An icon has one meaning in the whole app, and a command has the same icon in every menu, in Go to…, on its button and on the welcome page. A row of plain items has none. Every window has the RDPlex icon.

## Empty states

Say what belongs here in one sentence and offer the one thing that fills it. An empty search says what was searched for and offers to clear it.

## Words

- Say "connection", not "profile"; "computer", not "host"; "sign in", not "log on". The computer RDPlex runs on is "this PC", and the other one is "the remote computer" where both could be meant. Use the same words for a command in its button, its menu and Go to….
- Sentence case. A command that asks for more before it does anything ends in "…" in a menu and in Go to…. A button never does.
- A button may leave out the word that its page's title already says: **Duplicate** in Templates, **Duplicate selected connection…** in Go to….
- A window that has nothing left to confirm ends with **Close**, not "Done".
- A group inside another is written "Sydney / Production" where it's read, and "Sydney/Production" where it's typed, or in a line that says what to type.
- Claim only what is so: no "every", no number and nothing "left out" that RDPlex never has. A list of facts holds only what is known: an IP address has no name that could be found.
- A page that saves or copies something says what it leaves out.
- Say it once: a list of changes names each connection by its address, group and tags, not by the same sentence on every row.
- A duration is in words, "5 seconds" or "12 minutes", and only where it tells something.
- The status bar never contradicts the page of a session. When a session fails or waits for its computer, both use the same words.
- A page with nothing to report says so once, as an empty state, not as a list of "Unknown".
- Say what happened, then what to do. No codes in the first sentence, no blame, no "please", no exclamation marks.

## Which pattern each screen uses

| Screen | Pattern | Why |
|---|---|---|
| Home | Page: favourites as cards, every connection as a list, groups at the side | Finding a computer and choosing Connect is the main job, so it gets the whole window |
| Connections beside a session (Ctrl+B) | Narrow list with the same search, sections and menus | People who switch computers often keep the list in view |
| Tabs | In the title bar on Windows 11, with Home first; directly below it on Windows 10 and in High Contrast. A full strip scrolls by whole tabs and has a button that lists them all | A session gets almost the whole window |
| Session | One toolbar row: name and address, then icons, then a menu with everything else | Nothing can be drawn over a remote desktop, so its chrome has to be small |
| Session that isn't connected | One column: what happened, what is known, one next step, other ways back | One clear thing to do; details only for those who want them |
| Session in its own window | The same view in a standard window | The same controls in the same places |
| Connection editor, template editor | Pages with navigation | Many settings in groups; the first page alone makes an ordinary connection |
| Settings, edit together | Pages with navigation | Many settings in groups |
| Templates, saved views, tags | List with the selected item's details beside it | Comparing and changing without opening another dialog |
| Quick Connect, move to group, export, filters, saved view | One compact page | A short task |
| Add several connections | One page whose list takes the space | The length of the list isn't known |
| Import review, restore, connection check, workspace check | A list that scrolls, with its summary and buttons fixed | The length of the result isn't known |
| Security details | Names at the left, plain sentences at the right, under a title that names the connection | Read, not filled in |
| Keyboard shortcuts | Three columns of cards, fewer when the window is narrow | Looked up at a glance, and next to the window it's about |
| Workspace backup | One page that says what is included and what isn't, then its result in the same place, with the file and its folder. Cancelling goes back to that page | One decision, and it can take a while |
| Questions and warnings | One sentence, one explanation, two or three buttons | Read in a second |
| Go to… | Search with results. A connection has its environment beside it, and only the details that fit whole. A title or an explanation that is cut has a tooltip | The keyboard way to everything |

## Checking a change

`RDPlex.Tests` runs the layout audit on every window, dialog and page at 100% to 200%, in Light, Dark and High Contrast, with Windows' largest text and with very long names, and checks where every window opens. Its screen is 1920 × 1080 less the taskbar and title bar that Windows draws at each scale: at 175% a window can be 569 units high, not 590, with a title bar of about 31. A menu or another popup is measured at the real scale of its monitor only. Look at the changed windows as well: `RDPlex.Tests.exe --surfaces <folder> 100,175 "<name>"` takes pictures of them with fictional data.
