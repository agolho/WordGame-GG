using System.Collections.Generic;

namespace TileGame
{
    /// <summary>
    /// Prefix tree of the dictionary words that one level's letters could spell.
    /// Built per level so it stays small: a word is kept only when its length fits the
    /// word form area and the level has enough copies of each of its letters.
    /// </summary>
    internal sealed class WordTrie
    {
        internal sealed class Node
        {
            private Dictionary<char, Node> _children;

            public bool IsWord { get; set; }

            public Node Get(char letter)
            {
                if (_children == null) return null;
                return _children.TryGetValue(letter, out var child) ? child : null;
            }

            public Node GetOrAdd(char letter)
            {
                _children ??= new Dictionary<char, Node>();
                if (!_children.TryGetValue(letter, out var child))
                {
                    child = new Node();
                    _children[letter] = child;
                }
                return child;
            }
        }

        public Node Root { get; } = new Node();
        public int WordCount { get; private set; }

        public static WordTrie ForLetters(IEnumerable<string> dictionary, IReadOnlyList<char> levelLetters)
        {
            var available = new Dictionary<char, int>();
            foreach (var letter in levelLetters)
            {
                available.TryGetValue(letter, out var count);
                available[letter] = count + 1;
            }

            var trie = new WordTrie();
            var used = new Dictionary<char, int>();

            foreach (var rawWord in dictionary)
            {
                if (rawWord == null) continue;
                if (rawWord.Length < ScoreRules.MinWordLength || rawWord.Length > ScoreRules.MaxWordLength) continue;

                var word = rawWord.ToUpperInvariant();
                if (!CanSpell(word, available, used)) continue;

                var node = trie.Root;
                foreach (var letter in word)
                {
                    node = node.GetOrAdd(letter);
                }

                if (!node.IsWord)
                {
                    node.IsWord = true;
                    trie.WordCount++;
                }
            }

            return trie;
        }

        private static bool CanSpell(string word, Dictionary<char, int> available, Dictionary<char, int> used)
        {
            used.Clear();
            foreach (var letter in word)
            {
                if (!available.TryGetValue(letter, out var have)) return false;
                used.TryGetValue(letter, out var taken);
                if (taken >= have) return false;
                used[letter] = taken + 1;
            }
            return true;
        }
    }
}
