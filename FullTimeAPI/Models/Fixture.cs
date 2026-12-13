namespace FullTimeAPI.Models
{
    public class Fixture
    {
        public string FixtureDateTime { get; set; }
        public string HomeTeam { get; set; }
        public string AwayTeam { get; set; }
        public string Location { get; set; }
        public string Competition { get; set; }
        /// <summary>The Type column from Full-Time: "L" (league), "Cup", "CC" (county cup), ...</summary>
        public string Type { get; set; } = string.Empty;

    }
}
