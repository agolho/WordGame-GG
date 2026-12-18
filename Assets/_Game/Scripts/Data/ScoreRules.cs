namespace TileGame
{
    /// <summary>
    /// Scoring and word rules shared by the gameplay code and the level solver,
    /// so the solver always scores a level exactly the way the game does.
    /// </summary>
    public static class ScoreRules
    {
        public const int MinWordLength = 2;
        public const int MaxWordLength = 7;        // Word form area has 7 slots
        public const int WordLengthMultiplier = 10; // Word score = letter sum * length * 10
        public const int UnusedTilePenalty = 100;  // Subtracted per tile left at level end

        public static int CalculateWordScore(int letterSum, int wordLength)
        {
            return letterSum * wordLength * WordLengthMultiplier;
        }
    }
}
