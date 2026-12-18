# Word Tiles

A word puzzle built in Unity: letter tiles are stacked in mahjong-style layers, and only
tiles that are not covered can be picked. Build English words from the free tiles, score
them by letter value, and clear the board. Built as a take-home technical challenge.

## Features

- Mahjong-style blocking: a tile is playable only when nothing covers it
- Word validation against a full English dictionary
- Letter-based scoring with a per-level high score
- Undo, built on a move record of every tile placed
- Levels loaded from JSON level files
- Portrait and landscape layouts
- Save system (JSON in PlayerPrefs) with a custom inspector for debugging saves
- Tile object pooling, DOTween animations
- Auto-solver that finds the best possible score for each level (editor tool)
- In-game hints and a target score, powered by the solver

## Architecture

Unity 2022.3 · C# · DOTween

The scene has a single entry point. `Initializer` builds a `GameScriptsConfig` holding
references to every manager and gameplay script, then initializes each one through the
`IInitializable` interface. Managers get their dependencies from that config instead of
finding each other through singletons or `FindObjectOfType`, so start-up order is explicit
and each system can be read on its own.

| Path (`Assets/_Game/Scripts/`) | Responsibility |
| --- | --- |
| `Structure/Initializer.cs`, `IInitializable.cs`, `GameScriptsConfig.cs` | Entry point and dependency wiring |
| `Managers/LevelManager.cs`, `TileManager.cs` | Load level data, lay out tiles, track which tiles are free |
| `GameplayScripts/WordFormArea.cs`, `LetterTile.cs` | Picking tiles, forming and submitting words, undo |
| `Managers/ScoreManager.cs`, `Data/LetterScoreData.cs` | Letter values and scoring |
| `Utils/WordService.cs`, `Data/DictionaryData.cs` | Dictionary lookup |
| `Managers/SaveManager.cs`, `Editor/SaveManagerEditor.cs` | Persistence and its editor tooling |
| `Utils/TilePooler.cs` | Tile pooling |
| `Solver/LevelSolver.cs`, `Solver/WordTrie.cs`, `Editor/LevelSolverWindow.cs`, `Data/ScoreRules.cs` | Best-score solver and its editor window |
| `Managers/HintManager.cs` | In-game hints and target score |

## Auto-solver

Open **Tools > Word Tiles > Level Solver** and press **Solve all levels**. For each level it shows the
best possible score, the words to play in order (with tile ids), and whether that score is proven optimal.

It plays by the game's own rules (`ScoreRules` is shared with `ScoreManager`): a tile is pickable only
when nothing covers it, picking a tile frees the tiles under it straight away, words are 2 to 7 letters,
and each unused tile costs 100. A board state is the set of tiles left, stored as a 64-bit mask. A beam
search finds a good answer first. A depth-first branch-and-bound search then tries to beat it, caching
every board state it visits and skipping any branch whose upper bound can't beat the best answer so far.
Each level gets a time limit; if a search hits it, the window shows the best answer found so far and marks
it as not proven. With the current levels, all 20 are proven optimal, the slowest (62 tiles) in about 14 s.
The solver has no Unity dependencies beyond the level data types and runs on a worker thread.

### In-game hints

When a level starts, `HintManager` solves it in the background and shows the best possible score as a
target next to the score. The **Hint** button lights up the tiles of the best next word in spelling order
and says how long it is and what it scores; letters already in the word area go back to the board first.
The solution is kept as a plan, so while the player follows it the next hint is instant; after any other
word the next hint solves again from the current board (2 s limit). If no word can be played but tiles
are left, the hint ends the level instead of leaving the player stuck.

## What I would do next

- Show the solver's best score on the level end screen next to the player's score
- Optionally make hints cost points or limit them per level
- Tighten the end-of-level logic to cover remaining edge cases
- More animation, effects and sound

## Run it

Open the folder with Unity **2022.3.62f3**, open `Assets/_Game/Scenes/Gameplay.unity` and press Play.

## Author

Yusuf Bektas · [Portfolio](https://agolho.github.io) · [LinkedIn](https://www.linkedin.com/in/yusufbektas/)
