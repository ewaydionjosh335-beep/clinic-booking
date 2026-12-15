using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.Doctors;

[Authorize]
public class DirectoryModel(DoctorDirectoryService directoryService) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Name { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Specialty { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Language { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool OpeningsNext7Days { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? MinRating { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? SortBy { get; set; }

    [BindProperty(SupportsGet = true, Name = "page")]
    public int PageNumber { get; set; } = 1;

    public DoctorDirectoryResult Result { get; private set; } = null!;

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Name) ||
        !string.IsNullOrWhiteSpace(Specialty) ||
        !string.IsNullOrWhiteSpace(Language) ||
        OpeningsNext7Days ||
        MinRating.HasValue ||
        !string.Equals(DoctorDirectoryService.NormalizeSortBy(SortBy), "name", StringComparison.Ordinal);

    public bool CanBook => !User.IsDoctor();

    public async Task OnGetAsync()
    {
        SortBy = DoctorDirectoryService.NormalizeSortBy(SortBy);
        Result = await directoryService.SearchAsync(new DoctorDirectoryQuery(
            Name: Name,
            Specialty: Specialty,
            Language: Language,
            OpeningsNext7Days: OpeningsNext7Days,
            Page: PageNumber,
            PageSize: DoctorDirectoryService.DefaultPageSize,
            MinRating: MinRating,
            SortBy: SortBy));

        PageNumber = Result.Page;
    }

    public string FormatNextSlot(TimeSlot slot) =>
        $"{slot.Start:ddd, MMM d} · {slot.Start:HH:mm}";
}
