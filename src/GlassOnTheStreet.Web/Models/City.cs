namespace GlassOnTheStreet.Web.Models;

/// <summary>
/// Which city's police feed a row came from. Stored as an int: Minneapolis is 0 so every row imported before
/// St. Paul was added reads as Minneapolis without a data migration. Append new cities; never reorder.
/// </summary>
public enum City
{
    Minneapolis = 0,
    StPaul = 1
}
