using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace TileGame
{
    /// <summary>
    /// Editor window that runs the LevelSolver on the game's levels and shows the best possible
    /// score for each, with the words to play. The search runs on a worker thread, so the
    /// editor stays responsive and a run can be cancelled.
    /// </summary>
    public class LevelSolverWindow : EditorWindow
    {
        private class LevelRow
        {
            public string Title;
            public int TileCount;
            public PuzzleData Puzzle;
            public SolverResult Result;
            public bool Running;
            public bool ShowTiles;
        }

        [SerializeField] private LevelDatas levelDatas;
        [SerializeField] private DictionaryData dictionaryData;
        [SerializeField] private float timeLimitSeconds = 30f;

        private readonly List<LevelRow> _rows = new List<LevelRow>();
        private readonly object _lock = new object();
        private CancellationTokenSource _cancellation;
        private Task _task;
        private Vector2 _scroll;

        [MenuItem("Tools/Word Tiles/Level Solver")]
        public static void Open()
        {
            GetWindow<LevelSolverWindow>("Level Solver");
        }

        private void OnEnable()
        {
            if (levelDatas == null) levelDatas = Resources.Load<LevelDatas>("LevelDatas");
            if (dictionaryData == null) dictionaryData = Resources.Load<DictionaryData>("DictionaryData");
            LoadLevels();
            EditorApplication.update += RepaintWhileRunning;
        }

        private void OnDisable()
        {
            EditorApplication.update -= RepaintWhileRunning;
            _cancellation?.Cancel();
        }

        private bool IsRunning => _task != null && !_task.IsCompleted;

        private void RepaintWhileRunning()
        {
            if (IsRunning) Repaint();
        }

        #region Data

        private void LoadLevels()
        {
            _rows.Clear();
            if (levelDatas == null || levelDatas.levelDatas == null) return;

            for (var i = 0; i < levelDatas.levelDatas.Length; i++)
            {
                if (levelDatas.levelDatas[i] == null) continue;
                var puzzle = levelDatas.GetLevelData(i);
                _rows.Add(new LevelRow
                {
                    Title = puzzle.title,
                    TileCount = puzzle.tiles?.Count ?? 0,
                    Puzzle = puzzle
                });
            }
        }

        #endregion

        #region Solving

        private void StartSolving(IReadOnlyList<LevelRow> rows)
        {
            if (IsRunning || rows.Count == 0) return;
            if (dictionaryData == null)
            {
                Debug.LogError("Level Solver: no DictionaryData assigned.");
                return;
            }

            // Unity objects are read here, on the main thread; the worker only gets plain data
            var words = dictionaryData.GetWords().ToArray();
            var letterScores = new LetterScoreData();
            var solver = new LevelSolver(words, letterScores.GetScoreForLetter);
            var settings = new SolverSettings { TimeLimitMs = Mathf.RoundToInt(timeLimitSeconds * 1000f) };

            foreach (var row in rows)
            {
                row.Result = null;
                row.Running = true;
            }

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;

            _task = Task.Run(() =>
            {
                foreach (var row in rows)
                {
                    SolverResult result;
                    if (token.IsCancellationRequested)
                    {
                        result = new SolverResult { Cancelled = true };
                    }
                    else
                    {
                        try
                        {
                            result = solver.Solve(row.Puzzle, settings, token);
                        }
                        catch (Exception e)
                        {
                            result = new SolverResult { Error = e.Message };
                        }
                    }

                    lock (_lock)
                    {
                        row.Result = result;
                        row.Running = false;
                    }
                }
            }, token);
        }

        #endregion

        #region GUI

        private void OnGUI()
        {
            DrawSettings();
            EditorGUILayout.Space();
            DrawToolbar();
            EditorGUILayout.Space();

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            lock (_lock)
            {
                for (var i = 0; i < _rows.Count; i++)
                {
                    DrawRow(i, _rows[i]);
                }
            }
            EditorGUILayout.EndScrollView();
        }

        private void DrawSettings()
        {
            using (new EditorGUI.DisabledScope(IsRunning))
            {
                EditorGUI.BeginChangeCheck();
                levelDatas = (LevelDatas)EditorGUILayout.ObjectField("Levels", levelDatas, typeof(LevelDatas), false);
                if (EditorGUI.EndChangeCheck()) LoadLevels();

                dictionaryData = (DictionaryData)EditorGUILayout.ObjectField("Dictionary", dictionaryData,
                    typeof(DictionaryData), false);
                timeLimitSeconds = EditorGUILayout.FloatField(
                    new GUIContent("Time limit per level (s)",
                        "The exact search stops after this long and keeps the best answer it has. 0 = no limit."),
                    timeLimitSeconds);
            }
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(IsRunning))
                {
                    if (GUILayout.Button("Solve all levels")) StartSolving(_rows.ToList());
                    if (GUILayout.Button("Reload levels", GUILayout.Width(110))) LoadLevels();
                }

                using (new EditorGUI.DisabledScope(!IsRunning))
                {
                    if (GUILayout.Button("Cancel", GUILayout.Width(80))) _cancellation?.Cancel();
                }

                using (new EditorGUI.DisabledScope(IsRunning || _rows.All(r => r.Result == null)))
                {
                    if (GUILayout.Button("Copy report", GUILayout.Width(100)))
                    {
                        GUIUtility.systemCopyBuffer = BuildReport();
                    }
                }
            }
        }

        private void DrawRow(int index, LevelRow row)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField($"{index + 1}. {row.Title}", EditorStyles.boldLabel);
                    GUILayout.FlexibleSpace();
                    EditorGUILayout.LabelField($"{row.TileCount} tiles", GUILayout.Width(60));

                    using (new EditorGUI.DisabledScope(IsRunning))
                    {
                        if (GUILayout.Button("Solve", GUILayout.Width(60))) StartSolving(new[] { row });
                    }
                }

                if (row.Running)
                {
                    EditorGUILayout.LabelField("Solving...");
                    return;
                }

                var result = row.Result;
                if (result == null) return;

                if (!string.IsNullOrEmpty(result.Error))
                {
                    EditorGUILayout.HelpBox(result.Error, MessageType.Error);
                    return;
                }

                EditorGUILayout.LabelField("Best score",
                    $"{result.DisplayScore}  ({DescribeStatus(result)})");
                EditorGUILayout.LabelField("Words",
                    result.Steps.Count == 0 ? "-" : string.Join("  ", result.Steps.Select(s => $"{s.Word} {s.Score}")));
                EditorGUILayout.LabelField("Unused tiles",
                    $"{result.UnusedTiles} (-{result.UnusedTiles * ScoreRules.UnusedTilePenalty})");
                EditorGUILayout.LabelField("Search",
                    $"{result.StatesExplored:N0} board states, {result.CandidateWords:N0} candidate words, {result.Elapsed.TotalSeconds:F2}s");

                row.ShowTiles = EditorGUILayout.Foldout(row.ShowTiles, "Tile ids per word", true);
                if (!row.ShowTiles) return;

                EditorGUI.indentLevel++;
                foreach (var step in result.Steps)
                {
                    EditorGUILayout.LabelField(step.Word, string.Join(", ", step.TileIds));
                }
                EditorGUI.indentLevel--;
            }
        }

        private static string DescribeStatus(SolverResult result)
        {
            if (result.IsOptimal) return "optimal";
            if (result.Cancelled) return "cancelled, best found so far";
            if (result.TimedOut) return "time limit hit, best found so far";
            return "not proven optimal";
        }

        private string BuildReport()
        {
            var report = new StringBuilder();
            report.AppendLine("| # | Level | Tiles | Best score | Optimal | Words |");
            report.AppendLine("| --- | --- | --- | --- | --- | --- |");
            for (var i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                var result = row.Result;
                if (result == null) continue;

                var words = string.Join(" ", result.Steps.Select(s => s.Word));
                var score = string.IsNullOrEmpty(result.Error) ? result.DisplayScore.ToString() : result.Error;
                report.AppendLine(
                    $"| {i + 1} | {row.Title} | {row.TileCount} | {score} | {(result.IsOptimal ? "yes" : "no")} | {words} |");
            }
            return report.ToString();
        }

        #endregion
    }
}
