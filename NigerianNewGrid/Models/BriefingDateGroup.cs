using NigerianNewsGrid.Client.Models;
using System.Collections.ObjectModel;

namespace NigerianNewGrid.Models;

/// <summary>
/// Groups briefing stories by publish date for CollectionView display.
/// Inherits from ObservableCollection to support incremental in-place item appending without resetting scroll position.
/// </summary>
public class BriefingDateGroup : ObservableCollection<BriefingItem>
{
    public DateTime Date { get; set; }
    public string DateHeader { get; set; } = string.Empty;
    public string RelativeLabel { get; set; } = string.Empty;
    public IList<BriefingItem> Stories => this;

    public BriefingDateGroup() { }

    public BriefingDateGroup(IEnumerable<BriefingItem> items) : base(items) { }

    public static List<BriefingDateGroup> BuildDateGroups(List<BriefingItem> stories)
    {
        if (stories.Count == 0)
            return [];

        // Anchor sponsored & native ad cards to their surrounding organic story's date so
        // older active campaigns keep their deterministic TargetPosition slot instead of being
        // re-sorted to the bottom of the feed under their original creation date.
        var fallbackDate = stories
            .Where(s => !s.IsSponsored && !s.IsAdMobPlaceholder && s.PublishedAt.HasValue)
            .Select(s => s.PublishedAt!.Value.ToLocalTime().Date)
            .DefaultIfEmpty(DateTime.Today)
            .Max();

        var resolvedDates = new DateTime[stories.Count];
        DateTime? lastOrganicDate = null;

        for (int i = 0; i < stories.Count; i++)
        {
            var item = stories[i];
            if (!item.IsSponsored && !item.IsAdMobPlaceholder)
            {
                var date = (item.PublishedAt?.ToLocalTime().Date) ?? DateTime.Today;
                resolvedDates[i] = date;
                lastOrganicDate = date;
            }
            else if (lastOrganicDate.HasValue)
            {
                resolvedDates[i] = lastOrganicDate.Value;
            }
            else
            {
                // Sponsored/Ad item appears before any organic item (e.g., Slot #1/#2/#3):
                // anchor to the first upcoming organic story's date (or the newest organic date).
                DateTime? nextOrganicDate = null;
                for (int j = i + 1; j < stories.Count; j++)
                {
                    if (!stories[j].IsSponsored && !stories[j].IsAdMobPlaceholder)
                    {
                        nextOrganicDate = (stories[j].PublishedAt?.ToLocalTime().Date) ?? DateTime.Today;
                        break;
                    }
                }
                resolvedDates[i] = nextOrganicDate ?? fallbackDate;
            }
        }

        return stories
            .Select((item, idx) => (Item: item, GroupDate: resolvedDates[idx]))
            .GroupBy(x => x.GroupDate)
            .OrderByDescending(g => g.Key)
            .Select(g =>
            {
                var date = g.Key;
                var (header, relative) = date switch
                {
                    _ when date == DateTime.Today => ($"Today · {date:dddd, MMMM d, yyyy}", "Today"),
                    _ when date == DateTime.Today.AddDays(-1) => ($"Yesterday · {date:dddd, MMMM d, yyyy}", "Yesterday"),
                    _ => (date.ToString("dddd, MMMM d, yyyy"), date.ToString("MMM d"))
                };

                return new BriefingDateGroup(g.Select(x => x.Item))
                {
                    Date = date,
                    DateHeader = header,
                    RelativeLabel = relative
                };
            })
            .ToList();
    }
}
