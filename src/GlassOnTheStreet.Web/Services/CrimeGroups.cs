using GlassOnTheStreet.Web.Models;

namespace GlassOnTheStreet.Web.Services;

/// <param name="IsCrime">False for metrics that aren't counted as crimes (see MpdIncident.IsCrime).</param>
public record CrimeGroup(string Key, string Label, bool IsCrime, string Definition);

/// <summary>
/// Plain-language groups over MPD's offense names, so the site can say
/// "aggravated assault" or "theft from motor vehicle" instead of NIBRS
/// jargon. Built from the feed's own Offense_Category, Offense and Type
/// fields; nothing is guessed beyond that mapping.
/// </summary>
public static class CrimeGroups
{
    public static readonly IReadOnlyList<CrimeGroup> Crimes =
    [
        new("homicide", "Homicide", true, "MPD's \"Homicide Offenses\": murder and non-negligent manslaughter. Counted per victim."),
        new("agg-assault", "Aggravated assault", true, "MPD's \"Aggravated Assault\": an attack with a weapon or causing serious injury."),
        new("simple-assault", "Simple assault", true, "MPD's \"Simple Assault\": an attack without a weapon or serious injury."),
        new("intimidation", "Intimidation", true, "MPD's \"Intimidation\": threatening someone without a physical attack."),
        new("robbery", "Robbery", true, "MPD's \"Robbery\": taking property from a person by force or threat. Includes carjacking."),
        new("sex-offenses", "Sex offenses", true, "MPD's \"Sex Offenses\", all NIBRS sex offense types."),
        new("burglary", "Burglary", true, "MPD's \"Burglary/Breaking & Entering\": unlawful entry into a building."),
        new("theft-from-vehicle", "Theft from motor vehicle", true, "MPD's \"Theft From Motor Vehicle\": items taken from a car. MPD doesn't record whether a window was smashed or a door was unlocked."),
        new("vehicle-theft", "Motor vehicle theft", true, "MPD's \"Motor Vehicle Theft\": the whole vehicle taken."),
        new("parts-theft", "Vehicle parts theft", true, "MPD's \"Theft of Motor Vehicle Parts or Accessories\": catalytic converters, wheels, stereos and similar."),
        new("shoplifting", "Shoplifting", true, "MPD's \"Shoplifting\"."),
        new("other-larceny", "Other theft", true, "The rest of MPD's \"Larceny/Theft Offenses\", such as \"All Other Larceny\" and theft from a building."),
        new("vandalism", "Property damage / vandalism", true, "MPD's \"Destruction/Damage/Vandalism of Property\": graffiti, broken windows and other damage. Not specific to vehicles."),
        new("arson", "Arson", true, "MPD's \"Arson\"."),
        new("fraud", "Fraud", true, "MPD's \"Fraud Offenses\": credit card fraud, identity theft, swindles."),
        new("drugs", "Drug offenses", true, "MPD's \"Drug/Narcotic Offenses\"."),
        new("weapons", "Weapon law violations", true, "MPD's \"Weapon Law Violations\"."),
        new("other", "Other offenses", true, "Every other NIBRS offense in the feed, including stolen property, counterfeiting, kidnapping and trafficking."),
    ];

    /// <summary>Feed rows that describe activity but aren't crimes, or repeat a crime counted elsewhere.</summary>
    public static readonly IReadOnlyList<CrimeGroup> Metrics =
    [
        new("shots-fired", "Shots-fired calls", false, "ShotSpotter detections and 911 calls about gunfire. Counts of calls, not confirmed crimes."),
        new("gunshot-victims", "Gunshot wound victims", false, "MPD's \"Gunshot Wound Victims\" count. A separate tally from the offenses above."),
        new("domestic-agg-assault", "Domestic aggravated assault", false, "A subset of aggravated assault already counted above. Shown separately, never added in."),
        new("carjacking", "Carjacking", false, "A subset of robbery already counted above. Shown separately, never added in."),
    ];

    public static readonly IReadOnlyList<CrimeGroup> All = [.. Crimes, .. Metrics];

    private static readonly Dictionary<string, CrimeGroup> ByKey = All.ToDictionary(g => g.Key);

    private static readonly Dictionary<string, int> IndexByKey =
        All.Select((g, i) => (g.Key, i)).ToDictionary(x => x.Key, x => x.i);

    /// <summary>Position in <see cref="All"/>; the "other" group for anything unrecognized.</summary>
    public static int IndexOf(string key) => IndexByKey.TryGetValue(key, out var i) ? i : IndexByKey["other"];

    public static CrimeGroup? Find(string? key) =>
        key is not null && ByKey.TryGetValue(key, out var group) ? group : null;

    /// <summary>
    /// What each group means in St. Paul's feed, by the offense codes <see cref="ClassifyStPaul"/> files under it.
    /// St. Paul's public dataset covers only these 15 offense types: it has no intimidation, fraud or other offenses,
    /// and none of MPD's non-crime metrics. Its pages leave those groups out rather than show a zero that only means
    /// "not published".
    /// </summary>
    private static readonly Dictionary<string, string> StPaulDefinitions = new()
    {
        ["homicide"] = "St. Paul's homicide codes (100s): murder and non-negligent manslaughter. One per case, not per victim.",
        ["agg-assault"] = "St. Paul's aggravated assault codes (400s): an attack with a weapon or causing serious injury. Includes domestic aggravated assault.",
        ["simple-assault"] = "St. Paul's simple assault codes (800s): an attack without a weapon or serious injury.",
        ["robbery"] = "St. Paul's robbery codes (300s): taking property from a person by force or threat. Includes carjacking.",
        ["sex-offenses"] = "St. Paul's rape and sex offense codes (200s).",
        ["burglary"] = "St. Paul's burglary codes (500s): unlawful entry into a building.",
        ["theft-from-vehicle"] = "St. Paul's theft-from-auto codes (640s): items taken from a car. The city doesn't record whether a window was smashed or a door was unlocked.",
        ["vehicle-theft"] = "St. Paul's auto theft codes (700s): the whole vehicle taken.",
        ["parts-theft"] = "St. Paul's theft of auto parts codes (650s): catalytic converters, wheels and similar.",
        ["shoplifting"] = "St. Paul's shoplifting codes (630s).",
        ["other-larceny"] = "The rest of St. Paul's theft codes (600s), such as theft from a building.",
        ["vandalism"] = "St. Paul's criminal damage codes (1400s): graffiti, broken windows and other damage. Not specific to vehicles.",
        ["arson"] = "St. Paul's arson codes (900s).",
        ["drugs"] = "St. Paul's narcotics codes (1800s).",
        ["weapons"] = "Police reports of a firearm discharged in the city (code 2619), the only weapon offense St. Paul publishes. Not the same as MPD's shots-fired calls.",
        // Not one of the 15: no St. Paul row has landed here since 2019. It's defined so a new code the city starts
        // publishing still shows up, under this name, instead of silently swelling the total.
        ["other"] = "A St. Paul offense code outside the groups above.",
    };

    /// <summary>
    /// Whether a city's pages offer this group: St. Paul publishes 15 of them. A group with rows is shown anyway
    /// (see CrimeStatsService), so a code St. Paul adds later is never dropped from the table.
    /// </summary>
    public static bool AppliesTo(CrimeGroup group, City city) =>
        city != City.StPaul || (group.Key != "other" && StPaulDefinitions.ContainsKey(group.Key));

    /// <summary>The group's definition in the city's own terms.</summary>
    public static string DefinitionFor(CrimeGroup group, City city) =>
        city == City.StPaul && StPaulDefinitions.TryGetValue(group.Key, out var definition) ? definition : group.Definition;

    /// <summary>
    /// St. Paul feed codes that describe police activity, not a reported offense: proactive police visits (9954),
    /// community engagement events (9959), proactive foot patrols (9986) and death investigations (3100). In 2025
    /// proactive visits alone were 21,000 rows, more than every theft. They are left out of the import entirely,
    /// in the feed query, so the importer and the reconcile pass see the same rows.
    /// </summary>
    public const string StPaulOffenseFilter = "CODE < 9000 AND CODE <> 3100";

    /// <summary>
    /// Maps a St. Paul feed row to a group by its numeric offense code (the city's legacy UCR codes, not NIBRS).
    /// The code, not the INCIDENT label, decides: in 2022 the city mislabeled dozens of robberies as
    /// "Proactive Police Visit" and a homicide as "Criminal Damage", while their codes and INCIDENT_TYPE agreed.
    /// St. Paul publishes one row per case (its lead offense), so a domestic aggravated assault here is the case's
    /// offense and counts as aggravated assault, not as a repeat of one counted elsewhere the way MPD's subset rows do.
    /// </summary>
    public static CrimeGroup ClassifyStPaul(int code) => code switch
    {
        100 or 110 => ByKey["homicide"],
        >= 200 and < 300 => ByKey["sex-offenses"],
        >= 300 and < 400 => ByKey["robbery"],
        >= 400 and < 500 => ByKey["agg-assault"],
        >= 500 and < 600 => ByKey["burglary"],
        >= 630 and <= 633 => ByKey["shoplifting"],
        >= 640 and <= 643 => ByKey["theft-from-vehicle"],
        >= 650 and <= 653 => ByKey["parts-theft"],
        >= 600 and < 700 => ByKey["other-larceny"],
        >= 700 and < 800 => ByKey["vehicle-theft"],
        >= 800 and < 900 => ByKey["simple-assault"],
        >= 900 and < 1000 => ByKey["arson"],
        >= 1400 and < 1500 => ByKey["vandalism"],
        >= 1800 and < 1900 => ByKey["drugs"],
        // "Discharging a firearm in the city limits": a written police report of an unlawful discharge, which the
        // city counts as a crime. Not the same as MPD's shots-fired calls (ShotSpotter and 911 calls, unconfirmed).
        2619 => ByKey["weapons"],
        _ => ByKey["other"]
    };

    /// <summary>Maps one feed row to a group from its own category, offense and type fields.</summary>
    public static CrimeGroup Classify(string? offenseCategory, string? offense, string? type)
    {
        var category = offenseCategory?.Trim() ?? "";
        var name = offense?.Trim() ?? "";
        var rowType = type?.Trim() ?? "";

        if (rowType == "Shots Fired Calls" || category == "Shots Fired Calls")
        {
            return ByKey["shots-fired"];
        }

        if (rowType == "Gunshot Wound Victims" || category == "Gunshot Wound Victims")
        {
            return ByKey["gunshot-victims"];
        }

        if (category == "Subset of NIBRS Assault Offenses")
        {
            return ByKey["domestic-agg-assault"];
        }

        if (category == "Subset of NIBRS Robbery")
        {
            return ByKey["carjacking"];
        }

        return category switch
        {
            "Homicide Offenses" => ByKey["homicide"],
            "Assault Offenses" => name switch
            {
                "Aggravated Assault" => ByKey["agg-assault"],
                "Simple Assault" => ByKey["simple-assault"],
                "Intimidation" => ByKey["intimidation"],
                _ => ByKey["other"]
            },
            "Robbery" => ByKey["robbery"],
            "Sex Offenses" => ByKey["sex-offenses"],
            "Burglary/Breaking & Entering" => ByKey["burglary"],
            "Motor Vehicle Theft" => ByKey["vehicle-theft"],
            "Larceny/Theft Offenses" => name switch
            {
                "Theft From Motor Vehicle" => ByKey["theft-from-vehicle"],
                "Theft of Motor Vehicle Parts or Accessories" => ByKey["parts-theft"],
                "Shoplifting" => ByKey["shoplifting"],
                _ => ByKey["other-larceny"]
            },
            "Destruction/Damage/Vandalism of Property" => ByKey["vandalism"],
            "Arson" => ByKey["arson"],
            "Fraud Offenses" => ByKey["fraud"],
            "Drug/Narcotic Offenses" => ByKey["drugs"],
            "Weapon Law Violations" => ByKey["weapons"],
            _ => ByKey["other"]
        };
    }
}
