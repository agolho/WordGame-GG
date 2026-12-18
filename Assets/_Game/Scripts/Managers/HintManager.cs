using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace TileGame
{
    /// <summary>
    /// Brings the LevelSolver into the game.
    /// - When a level starts it solves the level in the background and shows the best possible score as a target.
    /// - The hint button lights up the tiles of the best next word on the current board, in spelling order.
    ///   Letters in the word form area go back to the board first, since the hint is for the whole board.
    /// - The solution is kept as a plan: while the player follows it, the next hint is instant;
    ///   when they play another word, the next hint solves again from the new board.
    /// - If no word can be played but tiles are left, the hint ends the level so the player is not stuck.
    /// </summary>
    public class HintManager : MonoBehaviour, IInitializable
    {
        [Header("UI")]
        [SerializeField] private Button hintButton;
        [SerializeField] private TextMeshProUGUI targetScoreText;
        [SerializeField] private TextMeshProUGUI hintMessageText;

        [Header("Settings")]
        [Tooltip("Time limit for solving the whole level when it starts (sets the target score).")]
        [SerializeField] private float levelSolveSeconds = 5f;
        [Tooltip("Time limit for solving the current board when a hint is asked for.")]
        [SerializeField] private float hintSolveSeconds = 2f;
        [SerializeField] private float messageSeconds = 3f;

        private TileManager _tileManager;
        private WordFormArea _wordFormArea;
        private LevelSolver _solver;

        private PuzzleData _puzzle;
        private CancellationTokenSource _levelCancellation;
        private List<SolverStep> _plan;          // Words still to play from the current board; null = unknown
        private int _boardVersion;               // Goes up each time a word is sent
        private bool _hintSolving;
        private bool _levelActive;

        private readonly List<LetterTile> _hintedTiles = new List<LetterTile>();
        private Tween _messageTween;
        private Coroutine _finishRoutine;

        #region Initialization

        public void Initialize(GameScriptsConfig config)
        {
            _tileManager = config.TileManager;
            _wordFormArea = config.WordFormArea;

            if (hintButton != null) hintButton.onClick.AddListener(OnHintPressed);
            SetTargetText("");
            ShowMessage("", 0f);
        }

        private LevelSolver GetSolver()
        {
            if (_solver != null) return _solver;

            var letterScores = new LetterScoreData();
            _solver = new LevelSolver(_tileManager.GetWordService().Words, letterScores.GetScoreForLetter);
            return _solver;
        }

        #endregion

        #region Game events

        public void OnLevelStarted(PuzzleData puzzle)
        {
            CancelLevelWork();
            _levelCancellation = new CancellationTokenSource();

            _puzzle = puzzle;
            _plan = null;
            _boardVersion = 0;
            _levelActive = true;
            ClearHint();
            ShowMessage("", 0f);
            SetHintButtonInteractable(true);
            SetTargetText("Target: ...");

            StartCoroutine(SolveRoutine(null, levelSolveSeconds, result =>
            {
                SetTargetText((result.IsOptimal ? "Best possible: " : "Target: ") + result.DisplayScore);
                AcceptPlan(result, 0);
            }));
        }

        public void OnTilePicked(LetterTile tile)
        {
            if (tile.IsHinted())
            {
                tile.SetHint(false);
                _hintedTiles.Remove(tile);
                return;
            }

            ClearHint(); // Player went their own way
        }

        public void OnWordSent(IList<int> tileIds)
        {
            _boardVersion++;
            ClearHint();

            if (_plan != null && _plan.Count > 0 && SameTiles(_plan[0].TileIds, tileIds))
            {
                _plan.RemoveAt(0); // Followed the plan
            }
            else
            {
                _plan = null; // Board changed in a way the plan does not cover
            }
        }

        public void OnLevelEnded()
        {
            _levelActive = false;
            CancelLevelWork();
            ClearHint();
            ShowMessage("", 0f);
        }

        private void OnDestroy()
        {
            CancelLevelWork();
        }

        #endregion

        #region Hints

        private void OnHintPressed()
        {
            if (!_levelActive || _hintSolving || _puzzle == null) return;
            if (!_wordFormArea.IsAvailable()) return; // A word is still animating out

            ClearHint();
            if (_wordFormArea.HasLetters()) _wordFormArea.UndoAll();

            if (_plan != null)
            {
                ShowNextStep();
                return;
            }

            _hintSolving = true;
            SetHintButtonInteractable(false);
            ShowMessage("Thinking...", 0f);

            var version = _boardVersion;
            var boardIds = _tileManager.GetBoardTiles().Select(tile => tile.GetTileId()).ToList();
            StartCoroutine(SolveRoutine(boardIds, hintSolveSeconds, result =>
            {
                if (AcceptPlan(result, version)) ShowNextStep();
            }, () =>
            {
                _hintSolving = false;
                SetHintButtonInteractable(_levelActive);
            }));
        }

        private void ShowNextStep()
        {
            if (_plan.Count == 0)
            {
                OnNoWordsLeft();
                return;
            }

            var step = _plan[0];
            var boardTiles = _tileManager.GetBoardTiles();
            var tiles = step.TileIds
                .Select(id => boardTiles.FirstOrDefault(tile => tile.GetTileId() == id))
                .ToList();

            if (tiles.Any(tile => tile == null))
            {
                // The plan no longer matches the board; solve again on the next press
                _plan = null;
                ShowMessage("Try the hint again", messageSeconds);
                return;
            }

            for (var i = 0; i < tiles.Count; i++)
            {
                tiles[i].SetHint(true, i);
                _hintedTiles.Add(tiles[i]);
            }

            ShowMessage($"Hint: a {step.Word.Length}-letter word for {step.Score} points", messageSeconds);
        }

        private void OnNoWordsLeft()
        {
            ShowMessage("No words left. Finishing the level...", 0f);
            SetHintButtonInteractable(false);
            if (_finishRoutine != null) StopCoroutine(_finishRoutine);
            _finishRoutine = StartCoroutine(FinishLevelAfterDelay());
        }

        private IEnumerator FinishLevelAfterDelay()
        {
            yield return new WaitForSeconds(1.5f);
            _finishRoutine = null;
            if (!_levelActive) yield break;
            if (_wordFormArea.HasLetters()) _wordFormArea.UndoAll(); // Picked meanwhile: back to the board so they count
            _tileManager.FinishLevel();
        }

        private void ClearHint()
        {
            foreach (var tile in _hintedTiles)
            {
                if (tile != null) tile.SetHint(false);
            }
            _hintedTiles.Clear();
        }

        #endregion

        #region Solving

        /// <summary>Keeps a solver result as the plan if the board has not changed since it was asked for.</summary>
        private bool AcceptPlan(SolverResult result, int boardVersion)
        {
            if (!string.IsNullOrEmpty(result.Error))
            {
                Debug.LogWarning($"Hint solver: {result.Error}");
                ShowMessage("No hint for this level", messageSeconds);
                return false;
            }

            if (boardVersion != _boardVersion) return false;
            if (_plan == null) _plan = new List<SolverStep>(result.Steps);
            return true;
        }

        /// <summary>
        /// Runs the solver on a worker thread (on the main thread for WebGL, which has no threads)
        /// and calls onResult on the main thread. Results that arrive after the level ended are dropped.
        /// </summary>
        private IEnumerator SolveRoutine(List<int> boardTileIds, float seconds, Action<SolverResult> onResult,
            Action onFinished = null)
        {
            var solver = GetSolver();
            var puzzle = _puzzle;
            var token = _levelCancellation.Token;
            var settings = new SolverSettings { TimeLimitMs = Mathf.RoundToInt(seconds * 1000f) };

#if UNITY_WEBGL && !UNITY_EDITOR
            yield return null; // Let "Thinking..." draw before the main thread is busy
            var result = solver.Solve(puzzle, boardTileIds, settings, token);
#else
            var task = Task.Run(() => solver.Solve(puzzle, boardTileIds, settings, token), token);
            while (!task.IsCompleted) yield return null;

            SolverResult result = null;
            if (task.IsFaulted)
            {
                Debug.LogException(task.Exception?.GetBaseException());
            }
            else if (!task.IsCanceled)
            {
                result = task.Result;
            }
#endif

            onFinished?.Invoke();
            if (result == null || token.IsCancellationRequested || result.Cancelled) yield break;
            onResult(result);
        }

        private void CancelLevelWork()
        {
            if (_finishRoutine != null)
            {
                StopCoroutine(_finishRoutine);
                _finishRoutine = null;
            }

            // Not disposed: a solve that is still running may read its token
            _levelCancellation?.Cancel();
            _levelCancellation = null;
        }

        private static bool SameTiles(IEnumerable<int> a, IEnumerable<int> b)
        {
            return new HashSet<int>(a).SetEquals(b);
        }

        #endregion

        #region UI

        private void SetHintButtonInteractable(bool state)
        {
            if (hintButton != null) hintButton.interactable = state;
        }

        private void SetTargetText(string text)
        {
            if (targetScoreText != null) targetScoreText.text = text;
        }

        /// <param name="seconds">How long to show it; 0 keeps it until the next message.</param>
        private void ShowMessage(string text, float seconds)
        {
            if (hintMessageText == null) return;

            _messageTween?.Kill();
            hintMessageText.text = text;
            hintMessageText.alpha = 1f;

            if (seconds <= 0f || string.IsNullOrEmpty(text)) return;
            _messageTween = hintMessageText.DOFade(0f, 0.5f).SetDelay(seconds);
        }

        #endregion
    }
}
