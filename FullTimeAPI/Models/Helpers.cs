using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace FullTimeAPI.Models
{
    public class Helpers
    {
        private static readonly string[] FullTextAttributes = { "title", "data-original-title", "data-title", "data-bs-original-title", "aria-label" };
        private static readonly Regex TypeCode = new(@"^[A-Za-z]{1,5}$", RegexOptions.Compiled);

        public static string NormalizeText(string input)
        {
            if (string.IsNullOrEmpty(input))
                return string.Empty;
            return Regex.Replace(input, @"\s+", " ").Trim();
        }

        /// <summary>
        /// Returns the untruncated text of a cell. Full-Time shortens long competition names
        /// on screen ("Soar Valley Press Sunday Youth U12 Co...") and keeps the full name in a
        /// tooltip attribute, so the longest candidate that extends the visible text wins.
        /// </summary>
        public static string FullText(HtmlNode? node)
        {
            if (node == null)
                return string.Empty;

            var visible = Clean(node.InnerText);
            var prefix = visible.TrimEnd('.', '…', ' ');
            var best = visible;

            foreach (var candidateNode in node.DescendantsAndSelf().Where(n => n.NodeType == HtmlNodeType.Element))
            {
                foreach (var attribute in FullTextAttributes)
                {
                    var candidate = Clean(candidateNode.GetAttributeValue(attribute, string.Empty));
                    if (candidate.Length <= best.Length)
                        continue;
                    if (prefix.Length == 0 || candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        best = candidate;
                }
            }

            return best;
        }

        /// <summary>
        /// Reads the Type column ("L", "Cup", "CC", ...). Looks for the type-col cell first and
        /// falls back to the row's first cell when it holds a short code.
        /// </summary>
        public static string RowType(HtmlNode row, string cellName)
        {
            var typeNode = row.SelectSingleNode($".//{cellName}[contains(@class, 'type-col')]");
            if (typeNode != null)
                return Clean(typeNode.InnerText);

            var firstCell = row.ChildNodes.FirstOrDefault(n => n.NodeType == HtmlNodeType.Element && n.Name == cellName);
            var text = Clean(firstCell?.InnerText);
            return TypeCode.IsMatch(text) ? text : string.Empty;
        }

        private static string Clean(string? input) => NormalizeText(HtmlEntity.DeEntitize(input ?? string.Empty));
    }
}
