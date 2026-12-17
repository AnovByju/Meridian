# Meridian address suggestions report

Windows x64, WinUI 3 + WebView2 · 2026-12-17 · Reference: the supplied Safari photograph.

## What changed

- Native address field with a magnifier, soft blue focus treatment, and bold query. Arrow or pointer selection shows a non-destructive inline preview with a muted provider suffix for search rows. Escape restores the typed text.
- One floating card centered below the field, with a 6 DIP gap, 17 DIP radius, thin rim, and width capped at the viewport edges. Ten results maximum, 28 DIP normal rows at default text size, inset blue selection, and bold prefix or mid-word matches.
- Local results come first, with Top Hit, Bookmarks, History, and other applicable groups. Google Suggestions are loaded after a short debounce. The request is cancellable and cookie-free; older responses cannot replace newer input. A failed request keeps local results. URLs, email-like input, calculator expressions, site shortcuts, and the separate private-window flow are not sent. Other selected search providers remain local-only. See Chromium's [Google suggestions URL reference](https://chromium.googlesource.com/chromium/src.git/+/refs/heads/main/components/policy/resources/templates/policy_definitions/DefaultSearchProvider/DefaultSearchProviderSuggestURL.yaml).
- Meridian's own Start Page blurs live under the native panel without reading back pixels or taking a screenshot. Other pages use native composition glass where available, with a readable fallback; high contrast uses system colors.
- Existing tab switching, recent-search removal, calculator, and site shortcuts retain their behavior.

## Requested checks

| # | Check | Result | Evidence / limitation |
| --- | --- | --- | --- |
| 1 | Open on first keystroke; hide on empty input | PASS | First local match opens immediately; empty input closes. If nothing local matches, opening waits for a nonempty remote reply. |
| 2 | Alignment at 100%, 150%, and 200%; resize | PASS automated; partial live DPI coverage | At native 100%, live width changed from 1065 to 905 DIP and the panel was aligned after layout settled. Geometry assertions passed at 100%, 150%, and 200%. Physical 150% and 200% display modes were not tested. The resize harness allows the native popup to reopen if the window manager dismisses it during the resize. |
| 3 | Popup above WebView2, not clipped | PASS native layout | Open popup is attached to the XAML popup root rather than the WebView host. Popup bounds and the native anchor were checked. No visual capture was taken. |
| 4 | Type, arrows, Enter, Esc | PASS automated | Exercised input state, arrow selection, Enter dispatch, and Escape restoring what was typed. No physical keystrokes or live result-page navigation were required for the new check. Existing navigation tests also passed. |
| 5 | Bold prefix and mid-word match | PASS | Verified case-preserving prefix, mid-word, and no-match output; the matched substring is bound to a bold run. |
| 6 | Rapid typing: no stale results or flicker | PASS state and geometry | A superseded response was rejected; changing result counts kept the same popup and anchor. A failed provider fixture kept local results. Visible flicker was not judged from a recording. |
| 7 | Existing suite; tabs, find, downloads, history, bookmarks, restore | PASS | All 252 Windows checks passed. A separate fresh-profile startup smoke test also passed. |

A one-off Google endpoint test with a fixed sample word returned a valid response. Ordering and failure cases used deterministic fixtures.

## Deviations and screenshots

No Apple assets or system UI are copied. The provider suffix appears when previewing a search row. Navigation rows can keep their native icon and secondary URL information, and existing open-tab results still switch to that tab. Exact macOS blur and shadow are not reproduced; external WebView2 pages can fall back to a tinted native surface.

No screenshots attached. Verification used live window measurements and disposable profiles, without capturing the user's desktop.

## Closeout

Separate Windows test build only; no installer, release, or GitHub push. All Meridian and test windows were closed normally after the tests. No Meridian process remained. Unrelated trackpad and Project Capsules edits were left untouched.

## Follow-up: blank suggestion rows

The screenshot showed the header but not the entries. The disposable reproduction found a 72 DIP content grid laid out inside a 28 DIP clipped row. The fix sizes the row and its contents together, separates the header from the selected pill, and prevents unintended spaces between matching-text runs. The palette now has a lighter blue-gray leading edge while retaining the one-panel blur.

The new test asserts visible in-bounds title and icon rectangles, exact text including the matched substring, and a shorter selection pill, for all four seeded results in both light and dark. **254 Windows checks passed**, including the existing resize check at 100% DPI. Physical 150% and 200% tests are still outstanding.

## Follow-up: section heading hover

Removed the native item-wide hover, pressed, and selected fill for Search only. The selection pill is now the only highlight; moving the pointer over a heading clears pointer selection but does not clear a keyboard selection. Heading clicks are handled without opening a suggestion.

**255 Windows checks passed**, including the heading-selection regression check and visible row text in light and dark.

## Follow-up: width guides

Reduced the dropdown from 1.32x to 1.17x the address field width to match the marked edges. The card remains centered and clamped inside narrow windows. Row heights, highlight, and blur are unchanged. All 255 Windows checks passed, including native resize and width geometry.

## Follow-up: neutral search tint

Reduced blue in the live glass, fallback fills, and focused field. The selected-row blue pill, focus outline, blur strength, dimensions, and selection behavior are unchanged. All 256 Windows checks passed, including the new neutral-tint check for light and dark.
