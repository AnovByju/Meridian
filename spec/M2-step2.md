# M2 Step 2: Toolbar anatomy matches the target
Reference images: spec\ref\what_i_want.jpg (target) and spec\ref\what_i_have.png (before).
Clean-room: no Apple assets, no SF Symbols, no Apple product names in visible text.

## Evidence rules (apply to every step)
- Every "Done when" item gets a named 2x crop or a measurement in the report. A claim
  without one counts as not done.
- Crops must show the whole element plus about 8px margin (whole toolbar, full capsule).
  A sliver of an edge is not evidence.
- Capture only after every tab has finished loading, unless the check is about the loading
  state; for those, use a hook that sets the state exactly.
- A number identical to an earlier reported number must be re-measured on the new state;
  say so.
- Delete or regenerate stale files in reports\m2\after\; list the final file set with
  timestamps.

## Goal
Left to right: traffic lights; sidebar pill; profile pill (person glyph, the name "Personal",
chevron; flyout with "Personal" checked and "New Private Window"; cosmetic only, no
multi-profile storage); back/forward pill with a hairline divider between the two buttons.
Right pill: Downloads (appears when there are downloads or one is active), Share, New Tab,
Tab Overview.
Share opens a flyout: Copy Link, Add Bookmark, Share via Windows. Bookmark keeps Ctrl+D.
The Extensions icon appears in the right pill only when at least one extension is installed.
History stays on Ctrl+H; give the flyout a sensible anchor and propose it in the report.

## Done when
- A screenshot matches the target's order and grouping (crops at 3 window widths: narrow,
  normal, wide; light and dark; whole toolbar).
- Every shortcut still works: Ctrl+L, Ctrl+T, Ctrl+D, Ctrl+H, Alt+Left, Alt+Right, Ctrl+R.
- Tooltips work on the new buttons.
- Keyboard Tab order is left to right, and every button has an accessible name.
- Self-tests are changed only where a moved button forced it; list which and why.

## Stop rules
Two failed attempts at a sub-goal: write the blocker into the report and stop.
Do not touch anything on the AGENTS.md "Not yet" list.
