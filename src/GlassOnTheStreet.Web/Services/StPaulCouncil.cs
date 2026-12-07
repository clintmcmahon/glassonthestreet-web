using System.Text.Json;

namespace GlassOnTheStreet.Web.Services;

/// <param name="Title">"Councilmember", "Council President" or "Council Vice President", as the city's pages give it.</param>
public record StPaulCouncilMember(int Ward, string Name, string Title, string Phone, string PageUrl);

public interface IStPaulCouncil
{
    IReadOnlyList<StPaulCouncilMember> All { get; }

    StPaulCouncilMember? Find(int ward);

    /// <summary>The date the names were last checked against stpaul.gov (ISO date).</summary>
    string RetrievedOn { get; }
}

/// <summary>
/// St. Paul's seven council members, from Data/stpaul-council.json. Unlike Minneapolis's (tools/build_wards.py), the
/// file is kept by hand: seven rows that change after an election or a vacancy. Pages show the date it was checked.
/// </summary>
public class StPaulCouncil : IStPaulCouncil
{
    private readonly Dictionary<int, StPaulCouncilMember> byWard = new();

    public StPaulCouncil()
        : this(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "stpaul-council.json")))
    {
    }

    public StPaulCouncil(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        RetrievedOn = root.GetProperty("retrievedOn").GetString()!;
        foreach (var w in root.GetProperty("wards").EnumerateArray())
        {
            var member = new StPaulCouncilMember(
                w.GetProperty("ward").GetInt32(),
                w.GetProperty("name").GetString()!,
                w.GetProperty("title").GetString()!,
                w.GetProperty("phone").GetString()!,
                w.GetProperty("pageUrl").GetString()!);
            byWard[member.Ward] = member;
        }

        All = byWard.Values.OrderBy(m => m.Ward).ToList();
    }

    public IReadOnlyList<StPaulCouncilMember> All { get; }

    public string RetrievedOn { get; }

    public StPaulCouncilMember? Find(int ward) => byWard.GetValueOrDefault(ward);
}
