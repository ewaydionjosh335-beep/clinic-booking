using System.Text;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Reports;

[Authorize(Roles = Roles.Admin)]
public class IndexModel(ReportService reportService, ClinicClock clock) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public DateOnly? From { get; set; }

    [BindProperty(SupportsGet = true)]
    public DateOnly? To { get; set; }

    public ClinicReportData Report { get; private set; } = null!;
    public DateOnly ClinicToday => clock.Today;

    public async Task OnGetAsync()
    {
        Report = await reportService.GetReportAsync(From, To);
        From = Report.StartDate;
        To = Report.EndDate;
    }

    public async Task<IActionResult> OnGetExportCsvAsync()
    {
        var report = await reportService.GetReportAsync(From, To);
        var csv = reportService.BuildSummaryCsv(report);
        var fileName = $"clinicbooking-report-{report.StartDate:yyyyMMdd}-{report.EndDate:yyyyMMdd}.csv";
        return File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", fileName);
    }
}
