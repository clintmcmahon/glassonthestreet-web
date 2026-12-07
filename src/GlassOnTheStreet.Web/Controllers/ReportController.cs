using Microsoft.AspNetCore.Mvc;

namespace GlassOnTheStreet.Web.Controllers;

[Route("report")]
public class ReportController : Controller
{
    [HttpGet("")]
    public IActionResult Index()
    {
        return View();
    }

    [HttpGet("confirmation")]
    public IActionResult Confirmation([FromQuery] bool showPoliceLink, [FromQuery] string? city)
    {
        ViewBag.ShowPoliceLink = showPoliceLink;
        ViewBag.City = Infrastructure.CityInfo.Parse(city);
        return View();
    }
}
