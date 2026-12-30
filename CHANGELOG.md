# Changelog

Changes since the last release (v0.4.1). Release notes for published versions are on the GitHub Releases page.

## Unreleased

- Lobby: on maps with more than six slots the player list keeps its scroll position. Opening a slot menu or adding an
  AI sent it back to the top. Setting `FixLobbyScroll` in `[Lobby]`, on by default.
- Necron Dominion income: recipes take an optional `dominionMaxIncomeModifier` (a number, or `"scale"`), which sets
  the scenario's `DominionIncomeOverrides.DominionMaxIncomeModifier`. The game divides a team's scarab coverage by
  its number of players, so the copied value capped Necron Dominion income too early on maps whose teams grew. All
  eight shipped recipes now use `"scale"` (keep the original cap per player). Values on game Patch 2:

  | Map | Team size | Before | After |
  |---|---|---|---|
  | Labyrinth of Steel (8 players) | 3 → 4 | -0.92 | -0.94 |
  | Scarred Land (8 players) | 3 → 4 | -0.96 | -0.97 |
  | Shallow Crossing (8 players) | 3 → 4 | -0.94 | -0.955 |
  | Wrecked Sprawl (8 players) | 1 → 2 | -0.89 | -0.945 |
  | Badzones (6 players) | 2 → 3 | -0.92 | -0.947 |
  | Badzones (8 players) | 2 → 4 | -0.92 | -0.96 |
  | Cold Haven (6 players) | 2 → 3 | -0.92 | -0.947 |
  | Cold Haven (8 players) | 2 → 4 | -0.92 | -0.96 |

  Not yet tested in the game.
- Developer tools: AutoPlay request `"tickStats": true` times every simulation tick and writes `ticks.tsv`
  (median, p95, max, ticks over the 62.5 ms budget); `tools/ticks.py` and `tools/runcheck.py` print it.
  `tools/propose.py` drafts set `"dominionMaxIncomeModifier": "scale"` and its header lists the income brackets.
