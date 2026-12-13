namespace FullTimeAPI.Models
{
    public class Result
    {
        public string FixtureDateTime { get; set; }
        public string HomeTeam { get; set; }
        public string Score { get; set; }
        public string HomeScore { get; set; }
        public string AwayScore { get; set; }
        public string AwayTeam { get; set; }
        public string Division { get; set; }
        /// <summary>The Type column from Full-Time: "L" (league), "Cup", "CC" (county cup), ...</summary>
        public string Type { get; set; } = string.Empty;

        /// <summary>The full competition name (same value as Division, which is kept for compatibility).</summary>
        public string Competition { get; set; } = string.Empty;

    }
}
