using Microsoft.AspNetCore.Mvc;
using WebsiteQuanLyThuVien.Services;
using WebsiteQuanLyThuVien.ViewModels;

namespace WebsiteQuanLyThuVien.Controllers;


public class HomeController : Controller
{
    private readonly IHomeService _homeService;

    public HomeController(IHomeService homeService)
    {
        _homeService = homeService;
    }
   public async Task<IActionResult> Index(CancellationToken cancellationToken)
{
    HomeViewModel homeViewModel = await _homeService.GetHomeAsync(cancellationToken);
    return View(homeViewModel);
}
}