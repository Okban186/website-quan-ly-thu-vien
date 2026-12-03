using Microsoft.AspNetCore.Mvc;

namespace WebsiteQuanLyThuVien.Controllers.Mvc;

[Route("card-registries")]
public class CardRegistrationController : Controller
{
    public IActionResult Register()
    {
        return View();
    }
}