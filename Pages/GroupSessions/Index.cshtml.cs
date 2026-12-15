using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace ClinicBooking.Pages.GroupSessions;

[Authorize]
public class IndexModel(
    GroupSessionService groupSessionService,
    DoctorService doctorService,
    ClinicServiceCatalog serviceCatalog) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public int? DoctorId { get; set; }

    [BindProperty(SupportsGet = true)]
    public int? ServiceId { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool IncludePast { get; set; }

    [BindProperty(SupportsGet = true)]
    public bool IncludeCancelled { get; set; }

    public List<GroupSessionSummary> Sessions { get; private set; } = [];
    public List<Doctor> ActiveDoctors { get; private set; } = [];
    public List<ClinicService> GroupServices { get; private set; } = [];
    public bool IsStaffOrAdmin { get; private set; }
    public bool IsDoctor { get; private set; }

    public bool HasActiveFilters =>
        DoctorId.HasValue || ServiceId.HasValue || IncludePast || IncludeCancelled;

    public async Task OnGetAsync()
    {
        IsStaffOrAdmin = User.IsStaffOrAdmin();
        IsDoctor = !IsStaffOrAdmin && User.IsDoctor();

        ActiveDoctors = await doctorService.GetActiveAsync();
        GroupServices = await serviceCatalog.GetActiveGroupServicesAsync();

        var effectiveDoctorId = DoctorId;
        if (IsDoctor)
        {
            var userId = User.GetUserId();
            var ownDoctor = userId is null ? null : await doctorService.GetByUserIdAsync(userId);
            effectiveDoctorId = ownDoctor?.Id;
            if (!effectiveDoctorId.HasValue)
            {
                Sessions = [];
                return;
            }
        }

        var showPast = (IsStaffOrAdmin || IsDoctor) && IncludePast;
        var showCancelled = (IsStaffOrAdmin || IsDoctor) && IncludeCancelled;

        Sessions = await groupSessionService.GetSessionsAsync(
            includePast: showPast,
            includeCancelled: showCancelled,
            doctorId: effectiveDoctorId,
            clinicServiceId: ServiceId);
    }
}
