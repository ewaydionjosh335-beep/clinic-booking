using System.ComponentModel.DataAnnotations;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.GroupSessions;

[Authorize(Roles = Roles.AdminOrStaff)]
public class CreateModel(
    GroupSessionService groupSessionService,
    DoctorService doctorService,
    ClinicServiceCatalog serviceCatalog,
    ClinicClock clock) : PageModel
{
    [BindProperty]
    public CreateInput Input { get; set; } = new();

    public List<ClinicService> GroupServices { get; private set; } = [];
    public SelectList DoctorOptions { get; private set; } = null!;
    public string ClinicTimeZoneId => clock.TimeZoneId;

    public class CreateInput
    {
        [Required(ErrorMessage = "Please select a group service.")]
        [Range(1, int.MaxValue, ErrorMessage = "Please select a group service.")]
        [Display(Name = "Group Service")]
        public int ClinicServiceId { get; set; }

        [Required(ErrorMessage = "Please select a doctor.")]
        [Range(1, int.MaxValue, ErrorMessage = "Please select a doctor.")]
        [Display(Name = "Doctor")]
        public int DoctorId { get; set; }

        [Required]
        [Display(Name = "Start Time")]
        public DateTime StartTime { get; set; }

        [Range(GroupSessionService.MinCapacity, GroupSessionService.MaxCapacity,
            ErrorMessage = "Capacity must be between 2 and 100 seats.")]
        public int Capacity { get; set; } = 10;
    }

    public async Task OnGetAsync()
    {
        var nextDay = clock.Today.AddDays(1);
        if (nextDay.DayOfWeek == DayOfWeek.Sunday)
        {
            nextDay = nextDay.AddDays(1);
        }

        Input.StartTime = nextDay.ToDateTime(new TimeOnly(10, 0));
        Input.Capacity = 10;
        await LoadDropdownsAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            await LoadDropdownsAsync();
            return Page();
        }

        var result = await groupSessionService.CreateSessionAsync(
            new CreateGroupSessionRequest(
                Input.DoctorId,
                Input.ClinicServiceId,
                Input.StartTime,
                Input.Capacity));

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not create group session.");
            await LoadDropdownsAsync();
            return Page();
        }

        TempData["StatusMessage"] = "Group session scheduled.";
        return RedirectToPage("./Details", new { id = result.SessionId });
    }

    private async Task LoadDropdownsAsync()
    {
        GroupServices = await serviceCatalog.GetActiveGroupServicesAsync();
        var doctors = await doctorService.GetActiveAsync();
        DoctorOptions = new SelectList(
            doctors.Select(d => new { d.Id, Label = $"{d.FullName} — {d.Specialization}" }),
            "Id",
            "Label",
            Input.DoctorId);
    }
}
