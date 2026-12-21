using System.Collections.ObjectModel;
using OpenWorker.UpdateContent.Res.Rows;

namespace OpenWorker.Gameplay.Modules.Names;

/// <summary>
/// The words a name entered by a player (a character, a league, a league position) may not hold, the rows of the name
/// filter table: a word is found in any case and anywhere in the name.
/// </summary>
public sealed class NameFilter(ReadOnlyCollection<NameFilterRow> rows)
{
    // An empty word is a hole in the table; it would be found in every name.
    private readonly string[] _words = [.. rows.Select(e => e.Word).Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)];

    public bool IsUsable(string name)
    {
        foreach (var word in _words)
        {
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
