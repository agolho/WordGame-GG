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

## Architecture

Unity 2021.3 · C# · DOTween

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

## What I would do next

- Finish the auto-solver that searches for the best possible score per level (part of the original brief, not done)
- Tighten the end-of-level logic to cover remaining edge cases
- More animation, effects and sound

## Run it

Open the folder with Unity **2021.3.18f1**, open `Assets/_Game/Scenes/Gameplay.unity` and press Play.

## Author

Yusuf Bektas · [Portfolio](https://agolho.github.io) · [LinkedIn](https://www.linkedin.com/in/yusufbektas/)
