using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace TileGame
{
    /// <summary>
    /// Settings for one solver run.
    /// </summary>
    public sealed class SolverSettings
    {
        /// <summary>Stop the exact search after this long and keep the best answer found. 0 = no limit.</summary>
        public int TimeLimitMs = 10000;

        /// <summary>States kept per step by the quick beam search that seeds the exact search.</summary>
        public int BeamWidth = 64;
    }

    /// <summary>
    /// One word in the solution, in the order it should be played.
    /// </summary>
    public sealed class SolverStep
    {
        public string Word;
        public int[] TileIds;  // Level tile ids, in the order they are picked
        public int Score;
    }

    public sealed class SolverResult
    {
        /// <summary>Final level score: word scores minus the unused-tile penalty (before the game clamps it at 0).</summary>
        public int BestScore;
        public int WordScoreTotal;
        public int UnusedTiles;
        public List<SolverStep> Steps = new List<SolverStep>();

        /// <summary>True when the search finished, so no sequence of words scores higher.</summary>
        public bool IsOptimal;
        public bool TimedOut;
        public bool Cancelled;

        public long StatesExplored;
        public int CandidateWords;
        public TimeSpan Elapsed;
        public string Error;

        /// <summary>The score the game would show for this solution.</summary>
        public int DisplayScore => Math.Max(0, BestScore);
    }

    /// <summary>
    /// Finds the highest possible score for a level.
    ///
    /// Game rules it follows: a tile can be picked only when no tile that covers it is still on the
    /// board; picking a tile frees what it covers straight away, so one word may use a tile and a tile
    /// under it; words are 2 to 7 letters; a word scores letter sum * length * 10; each tile left at the
    /// end costs 100. The level ends when no word can be played.
    ///
    /// How it searches: a board state is the set of tiles still on it (a 64-bit mask, so levels are
    /// limited to 64 tiles). A beam search first finds a good answer quickly. A depth-first
    /// branch-and-bound search then tries to beat it, remembering every board state it has seen,
    /// and skips any state whose upper bound (every remaining letter in a 7-letter word) cannot beat
    /// the best answer so far. If that search finishes, the answer is proven optimal; if it runs out
    /// of time, the best answer found so far is returned and IsOptimal is false.
    ///
    /// Has no Unity dependencies besides the level data types, so it can run on a worker thread.
    /// </summary>
    public sealed class LevelSolver
    {
        private const int MaxTiles = 64;

        private readonly IEnumerable<string> _dictionary;
        private readonly Func<char, int> _letterScore;

        /// <param name="dictionary">Valid words (any case).</param>
        /// <param name="letterScore">Letter value, the same one the game uses.</param>
        public LevelSolver(IEnumerable<string> dictionary, Func<char, int> letterScore)
        {
            _dictionary = dictionary ?? throw new ArgumentNullException(nameof(dictionary));
            _letterScore = letterScore ?? throw new ArgumentNullException(nameof(letterScore));
        }

        /// <summary>Solve a level from the start.</summary>
        public SolverResult Solve(PuzzleData puzzle, SolverSettings settings = null,
            CancellationToken cancellationToken = default)
        {
            return Solve(puzzle, null, settings, cancellationToken);
        }

        /// <summary>
        /// Solve a level part way through: only the tiles in remainingTileIds are still on the board
        /// (null = all of them). The score covers the rest of the level: the words still to play
        /// minus the penalty for tiles left at the end.
        /// </summary>
        public SolverResult Solve(PuzzleData puzzle, ICollection<int> remainingTileIds, SolverSettings settings = null,
            CancellationToken cancellationToken = default)
        {
            settings ??= new SolverSettings();
            var stopwatch = Stopwatch.StartNew();

            if (puzzle?.tiles == null || puzzle.tiles.Count == 0)
            {
                return new SolverResult { Error = "Level has no tiles.", IsOptimal = true };
            }

            if (puzzle.tiles.Count > MaxTiles)
            {
                return new SolverResult { Error = $"Level has {puzzle.tiles.Count} tiles; the solver supports up to {MaxTiles}." };
            }

            Board board;
            try
            {
                board = Board.FromPuzzle(puzzle, _letterScore);
            }
            catch (InvalidOperationException e)
            {
                return new SolverResult { Error = e.Message };
            }

            var fullBoard = board.Count == 64 ? ulong.MaxValue : (1UL << board.Count) - 1;
            var startMask = fullBoard;
            if (remainingTileIds != null)
            {
                startMask = 0UL;
                for (var i = 0; i < board.Count; i++)
                {
                    if (remainingTileIds.Contains(board.Ids[i])) startMask |= 1UL << i;
                }
            }

            var remainingLetters = new List<char>();
            for (var i = 0; i < board.Count; i++)
            {
                if ((startMask & (1UL << i)) != 0) remainingLetters.Add(board.Letters[i]);
            }

            var trie = WordTrie.ForLetters(_dictionary, remainingLetters);
            var search = new Search(board, trie, startMask, settings, cancellationToken, stopwatch);
            var result = search.Run();
            result.CandidateWords = trie.WordCount;
            result.Elapsed = stopwatch.Elapsed;
            return result;
        }

        #region Board

        private sealed class Board
        {
            public int Count;
            public int[] Ids;
            public char[] Letters;
            public int[] Values;
            public ulong[] Parents; // Tiles covering each tile

            public static Board FromPuzzle(PuzzleData puzzle, Func<char, int> letterScore)
            {
                var tiles = puzzle.tiles;
                var board = new Board
                {
                    Count = tiles.Count,
                    Ids = new int[tiles.Count],
                    Letters = new char[tiles.Count],
                    Values = new int[tiles.Count],
                    Parents = new ulong[tiles.Count]
                };

                var indexById = new Dictionary<int, int>();
                for (var i = 0; i < tiles.Count; i++)
                {
                    var tile = tiles[i];
                    if (string.IsNullOrEmpty(tile.character))
                        throw new InvalidOperationException($"Tile {tile.id} has no letter.");
                    if (indexById.ContainsKey(tile.id))
                        throw new InvalidOperationException($"Tile id {tile.id} is used twice.");

                    indexById[tile.id] = i;
                    board.Ids[i] = tile.id;
                    board.Letters[i] = char.ToUpperInvariant(tile.character[0]);
                    board.Values[i] = letterScore(board.Letters[i]);
                }

                for (var i = 0; i < tiles.Count; i++)
                {
                    if (tiles[i].children == null) continue;
                    foreach (var childId in tiles[i].children)
                    {
                        if (!indexById.TryGetValue(childId, out var child))
                            throw new InvalidOperationException($"Tile {tiles[i].id} covers missing tile {childId}.");
                        board.Parents[child] |= 1UL << i;
                    }
                }

                return board;
            }
        }

        #endregion

        #region Search

        private sealed class Move
        {
            public ulong Used;
            public int Score;
            public int[] Tiles; // Board indices in pick order
        }

        private sealed class Entry
        {
            public bool Exact;  // Value is exact; otherwise it is an upper bound
            public int Value;
            public Move Best;   // Best move when Exact (null at the end of the level)
        }

        private sealed class BeamState
        {
            public ulong Mask;
            public int Score;
            public int Rank;
            public BeamState Parent;
            public Move Move;
        }

        private sealed class BudgetExceededException : Exception
        {
        }

        private sealed class Search
        {
            private readonly Board _board;
            private readonly WordTrie _trie;
            private readonly SolverSettings _settings;
            private readonly CancellationToken _cancellationToken;
            private readonly Stopwatch _stopwatch;
            private readonly ulong _startMask;

            private readonly Dictionary<ulong, Entry> _memo = new Dictionary<ulong, Entry>();
            private readonly int[] _path = new int[ScoreRules.MaxWordLength];
            private long _states;
            private bool _cancelled;

            public Search(Board board, WordTrie trie, ulong startMask, SolverSettings settings,
                CancellationToken cancellationToken, Stopwatch stopwatch)
            {
                _board = board;
                _trie = trie;
                _startMask = startMask;
                _settings = settings;
                _cancellationToken = cancellationToken;
                _stopwatch = stopwatch;
            }

            public SolverResult Run()
            {
                // 1. Quick, good answer from the beam search
                var incumbent = BeamSearch(_startMask);
                var result = BuildResultFromBeam(incumbent);

                // 2. Try to beat it, or prove it cannot be beaten
                try
                {
                    var value = SearchValue(_startMask, incumbent.Score);
                    if (value > incumbent.Score)
                    {
                        result = BuildResultFromMemo(_startMask);
                    }
                    result.IsOptimal = true;
                }
                catch (BudgetExceededException)
                {
                    result.TimedOut = !_cancelled;
                    result.Cancelled = _cancelled;
                }

                result.StatesExplored = _states;
                return result;
            }

            /// <summary>
            /// Returns the best final score from this board if it is above alpha (exact),
            /// otherwise an upper bound that is at most alpha.
            /// </summary>
            private int SearchValue(ulong mask, int alpha)
            {
                if (_memo.TryGetValue(mask, out var entry) && (entry.Exact || entry.Value <= alpha))
                {
                    return entry.Value;
                }

                var upperBound = UpperBound(mask);
                if (upperBound <= alpha) return upperBound;

                CheckBudget();
                _states++;

                var moves = GenerateMoves(mask);
                if (moves.Count == 0)
                {
                    var endValue = -ScoreRules.UnusedTilePenalty * PopCount(mask);
                    _memo[mask] = new Entry { Exact = true, Value = endValue };
                    return endValue;
                }

                var best = int.MinValue;
                Move bestMove = null;
                foreach (var move in moves)
                {
                    var threshold = Math.Max(alpha, best) - move.Score;
                    var value = move.Score + SearchValue(mask & ~move.Used, threshold);
                    if (value <= best) continue;
                    best = value;
                    bestMove = move;
                }

                var exact = best > alpha;
                _memo[mask] = new Entry { Exact = exact, Value = best, Best = exact ? bestMove : null };
                return best;
            }

            /// <summary>
            /// No word is longer than 7 letters (or than the tiles left), so no remaining tile
            /// can earn more than its value * that length * 10. The unused-tile penalty is never positive.
            /// </summary>
            private int UpperBound(ulong mask)
            {
                var letterSum = 0;
                var count = 0;
                for (var bits = mask; bits != 0; bits &= bits - 1)
                {
                    letterSum += _board.Values[TrailingZeroCount(bits)];
                    count++;
                }
                var longestWord = Math.Min(ScoreRules.MaxWordLength, count);
                return ScoreRules.CalculateWordScore(letterSum, longestWord);
            }

            private void CheckBudget()
            {
                if ((_states & 1023) != 0) return;

                if (_cancellationToken.IsCancellationRequested)
                {
                    _cancelled = true;
                    throw new BudgetExceededException();
                }

                if (_settings.TimeLimitMs > 0 && _stopwatch.ElapsedMilliseconds > _settings.TimeLimitMs)
                {
                    throw new BudgetExceededException();
                }
            }

            #region Moves

            /// <summary>
            /// Every distinct set of tiles that spells a word from this board, best scoring first.
            /// Tiles are picked one at a time, and each pick frees the tiles under it.
            /// </summary>
            private List<Move> GenerateMoves(ulong mask)
            {
                var found = new Dictionary<ulong, Move>();
                Extend(_trie.Root, mask, 0UL, 0, 0, found);

                var moves = new List<Move>(found.Values);
                moves.Sort((a, b) => b.Score.CompareTo(a.Score));
                return moves;
            }

            private void Extend(WordTrie.Node node, ulong remaining, ulong used, int length, int letterSum,
                Dictionary<ulong, Move> found)
            {
                if (node.IsWord && length >= ScoreRules.MinWordLength && !found.ContainsKey(used))
                {
                    var tiles = new int[length];
                    Array.Copy(_path, tiles, length);
                    found[used] = new Move
                    {
                        Used = used,
                        Score = ScoreRules.CalculateWordScore(letterSum, length),
                        Tiles = tiles
                    };
                }

                if (length == ScoreRules.MaxWordLength) return;

                for (var bits = remaining; bits != 0; bits &= bits - 1)
                {
                    var index = TrailingZeroCount(bits);
                    if ((_board.Parents[index] & remaining) != 0) continue; // Still covered

                    var child = node.Get(_board.Letters[index]);
                    if (child == null) continue;

                    var bit = 1UL << index;
                    _path[length] = index;
                    Extend(child, remaining & ~bit, used | bit, length + 1, letterSum + _board.Values[index], found);
                }
            }

            #endregion

            #region Beam search

            private BeamState BeamSearch(ulong startMask)
            {
                var root = new BeamState { Mask = startMask };
                BeamState bestEnd = null;
                var bestEndScore = int.MinValue;
                var beam = new List<BeamState> { root };

                while (beam.Count > 0)
                {
                    var next = new Dictionary<ulong, BeamState>();
                    foreach (var state in beam)
                    {
                        if (_cancellationToken.IsCancellationRequested) break;

                        var moves = GenerateMoves(state.Mask);
                        if (moves.Count == 0)
                        {
                            var endScore = state.Score - ScoreRules.UnusedTilePenalty * PopCount(state.Mask);
                            if (endScore > bestEndScore)
                            {
                                bestEndScore = endScore;
                                bestEnd = state;
                            }
                            continue;
                        }

                        foreach (var move in moves)
                        {
                            var mask = state.Mask & ~move.Used;
                            var score = state.Score + move.Score;
                            if (next.TryGetValue(mask, out var existing) && existing.Score >= score) continue;

                            next[mask] = new BeamState
                            {
                                Mask = mask,
                                Score = score,
                                // Rank by what the board would be worth if the level ended here
                                Rank = score - ScoreRules.UnusedTilePenalty * PopCount(mask),
                                Parent = state,
                                Move = move
                            };
                        }
                    }

                    beam = new List<BeamState>(next.Values);
                    beam.Sort((a, b) => b.Rank.CompareTo(a.Rank));
                    if (beam.Count > _settings.BeamWidth)
                    {
                        beam.RemoveRange(_settings.BeamWidth, beam.Count - _settings.BeamWidth);
                    }
                }

                if (bestEnd == null) // Cancelled before any line of play finished
                {
                    bestEnd = root;
                    bestEndScore = -ScoreRules.UnusedTilePenalty * PopCount(root.Mask);
                }

                // From here on Score holds the final level score, penalty included
                return new BeamState
                {
                    Mask = bestEnd.Mask,
                    Score = bestEndScore,
                    Parent = bestEnd.Parent,
                    Move = bestEnd.Move
                };
            }

            #endregion

            #region Results

            private SolverResult BuildResultFromBeam(BeamState end)
            {
                var moves = new List<Move>();
                for (var state = end; state != null && state.Move != null; state = state.Parent)
                {
                    moves.Add(state.Move);
                }
                moves.Reverse();
                return BuildResult(moves, end.Mask);
            }

            private SolverResult BuildResultFromMemo(ulong mask)
            {
                var moves = new List<Move>();
                while (_memo.TryGetValue(mask, out var entry) && entry.Exact && entry.Best != null)
                {
                    moves.Add(entry.Best);
                    mask &= ~entry.Best.Used;
                }
                return BuildResult(moves, mask);
            }

            private SolverResult BuildResult(List<Move> moves, ulong remainingMask)
            {
                var result = new SolverResult();
                foreach (var move in moves)
                {
                    var word = new char[move.Tiles.Length];
                    var ids = new int[move.Tiles.Length];
                    for (var i = 0; i < move.Tiles.Length; i++)
                    {
                        word[i] = _board.Letters[move.Tiles[i]];
                        ids[i] = _board.Ids[move.Tiles[i]];
                    }

                    result.Steps.Add(new SolverStep { Word = new string(word), TileIds = ids, Score = move.Score });
                    result.WordScoreTotal += move.Score;
                }

                result.UnusedTiles = PopCount(remainingMask);
                result.BestScore = result.WordScoreTotal - ScoreRules.UnusedTilePenalty * result.UnusedTiles;
                return result;
            }

            #endregion

            #region Bits

            private static int PopCount(ulong value)
            {
                var count = 0;
                for (; value != 0; value &= value - 1) count++;
                return count;
            }

            private const ulong DeBruijn64 = 0x03F79D71B4CB0A89UL;

            private static readonly int[] DeBruijnIndex =
            {
                0, 1, 48, 2, 57, 49, 28, 3, 61, 58, 50, 42, 38, 29, 17, 4,
                62, 55, 59, 36, 53, 51, 43, 22, 45, 39, 33, 30, 24, 18, 12, 5,
                63, 47, 56, 27, 60, 41, 37, 16, 54, 35, 52, 21, 44, 32, 23, 11,
                46, 26, 40, 15, 34, 20, 31, 10, 25, 14, 19, 9, 13, 8, 7, 6
            };

            /// <summary>Index of the lowest set bit (value must not be 0).</summary>
            private static int TrailingZeroCount(ulong value)
            {
                var lowestBit = value & (~value + 1);
                return DeBruijnIndex[(lowestBit * DeBruijn64) >> 58];
            }

            #endregion
        }

        #endregion
    }
}
