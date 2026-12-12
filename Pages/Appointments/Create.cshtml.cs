using System.ComponentModel.DataAnnotations;
using System.Globalization;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Appointments;

public class CreateModel(
    AppointmentService appointmentService,
    AvailabilityService availabilityService,
    PatientService patientService,
    DoctorService doctorService,
    ClinicServiceCatalog serviceCatalog,
    ClinicClock clock) : PageModel
{
    [BindProperty]
    public Appointment Appointment { get; set; } = new();

    [BindProperty]
    public PatientSlotBookingInput PatientBooking { get; set; } = new();

    public SelectList? PatientOptions { get; private set; }
    public SelectList DoctorOptions { get; private set; } = null!;
    public SelectList ServiceOptions { get; private set; } = null!;
    public List<ClinicService> ActiveServices { get; private set; } = [];
    public bool IsStaffOrAdmin { get; private set; }
    public string? CurrentPatientName { get; private set; }
    public bool ShowAvailability { get; private set; }
    public string? SelectedDoctorName { get; private set; }
    public DateOnly SelectedDate { get; private set; }
    public List<TimeSlot> AvailableSlots { get; private set; } = [];
    public BookableSlotsResult? PatientSlotsResult { get; private set; }
    public DateOnly MinBookingDate => clock.Today;
    public DateOnly MaxBookingDate => clock.Today.AddDays(availabilityService.BookingWindowDays);
    public string NoticeLabel => AvailabilityService.FormatNoticeDuration(availabilityService.MinimumNoticeMinutes);
    public int BookingWindowDays => availabilityService.BookingWindowDays;

    public class PatientSlotBookingInput
    {
        [Required(ErrorMessage = "Please select a service.")]
        [Range(1, int.MaxValue, ErrorMessage = "Please select a service.")]
        [Display(Name = "Service")]
        public int ServiceId { get; set; }

        [Required(ErrorMessage = "Please select a doctor.")]
        [Range(1, int.MaxValue, ErrorMessage = "Please select a doctor.")]
        [Display(Name = "Doctor")]
        public int DoctorId { get; set; }

        [Required(ErrorMessage = "Please choose a date.")]
        [Display(Name = "Date")]
        public DateOnly Date { get; set; }

        [Required(ErrorMessage = "Please select an available time slot.")]
        [Display(Name = "Time Slot")]
        public string SlotStart { get; set; } = string.Empty;

        [Required(ErrorMessage = "Please enter a reason for your visit.")]
        [StringLength(500)]
        public string Reason { get; set; } = string.Empty;
    }

    public async Task<IActionResult> OnGetAsync(int? serviceId = null, int? doctorId = null, DateOnly? date = null)
    {
        IsStaffOrAdmin = User.IsStaffOrAdmin();
        Patient? ownPatient = null;

        if (!IsStaffOrAdmin)
        {
            ownPatient = await GetOwnPatientAsync();
            if (ownPatient is null)
            {
                return Forbid();
            }

            Appointment.PatientId = ownPatient.Id;
            CurrentPatientName = $"{ownPatient.FirstName} {ownPatient.LastName} ({ownPatient.Email})";
        }

        var nextDay = clock.Today.AddDays(1);
        if (nextDay.DayOfWeek == DayOfWeek.Sunday)
        {
            nextDay = nextDay.AddDays(1);
        }

        if (IsStaffOrAdmin)
        {
            Appointment.StartTime = nextDay.ToDateTime(new TimeOnly(9, 0));
            Appointment.EndTime = nextDay.ToDateTime(new TimeOnly(9, 30));
        }
        else
        {
            PatientBooking.Date = date ?? nextDay;
            if (serviceId.HasValue)
            {
                PatientBooking.ServiceId = serviceId.Value;
            }
            if (doctorId.HasValue)
            {
                PatientBooking.DoctorId = doctorId.Value;
            }
        }

        await LoadDropdownsAsync();

        if (!IsStaffOrAdmin && PatientBooking.ServiceId > 0 && PatientBooking.DoctorId > 0)
        {
            await LoadPatientSlotsAsync(ownPatient!.Id);
        }

        return Page();
    }

    public async Task<IActionResult> OnGetSlotsAsync(int serviceId, int doctorId, DateOnly date)
    {
        int? patientId = null;
        if (!User.IsStaffOrAdmin())
        {
            var ownPatient = await GetOwnPatientAsync();
            if (ownPatient is null)
            {
                return Forbid();
            }

            patientId = ownPatient.Id;
        }

        var service = await serviceCatalog.GetByIdAsync(serviceId);
        if (service is null || !service.IsActive)
        {
            return new JsonResult(new
            {
                available = false,
                message = "Please select an active service.",
                slots = Array.Empty<object>()
            });
        }

        var result = await availabilityService.GetBookableSlotsAsync(
            doctorId,
            date,
            service.DurationMinutes,
            patientId: patientId,
            enforceBookingWindow: true);

        return new JsonResult(new
        {
            available = result.IsAvailable,
            message = result.Message,
            serviceName = service.Name,
            durationMinutes = service.DurationMinutes,
            slots = result.Slots.Select(s => new
            {
                value = s.Start.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
                label = $"{s.Start:HH:mm} – {s.End:HH:mm}"
            })
        });
    }

    public async Task<IActionResult> OnPostAsync()
    {
        IsStaffOrAdmin = User.IsStaffOrAdmin();

        if (!IsStaffOrAdmin)
        {
            return await HandlePatientPostAsync();
        }

        // Staff / Admin booking flow: keep only Appointment.* ModelState keys (drop fallback unprefixed keys).
        foreach (var key in ModelState.Keys.Where(k => !k.StartsWith($"{nameof(Appointment)}.", StringComparison.Ordinal)).ToList())
        {
            ModelState.Remove(key);
        }

        if (!ModelState.IsValid)
        {
            await LoadDropdownsAsync();
            return Page();
        }

        var result = await appointmentService.CreateAsync(Appointment, isPatientActor: false, actor: User.GetActorLabel());
        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not book appointment.");
            if (result.IsConflict)
            {
                await LoadAvailabilityAsync();
            }
            await LoadDropdownsAsync();
            return Page();
        }

        TempData["StatusMessage"] = $"Appointment confirmed (Reference: {result.BookingReference}).";
        if (!string.IsNullOrEmpty(result.Warning))
        {
            TempData["WarningMessage"] = result.Warning;
        }
        return RedirectToPage("./Index");
    }

    private async Task<IActionResult> HandlePatientPostAsync()
    {
        var ownPatient = await GetOwnPatientAsync();
        if (ownPatient is null)
        {
            return Forbid();
        }

        CurrentPatientName = $"{ownPatient.FirstName} {ownPatient.LastName} ({ownPatient.Email})";

        // Never trust Appointment.* or unprefixed fallback keys on the patient slot flow.
        foreach (var key in ModelState.Keys.Where(k => !k.StartsWith($"{nameof(PatientBooking)}.", StringComparison.Ordinal)).ToList())
        {
            ModelState.Remove(key);
        }

        if (!ModelState.IsValid)
        {
            await LoadDropdownsAsync();
            await LoadPatientSlotsAsync(ownPatient.Id);
            return Page();
        }

        if (!DateTime.TryParseExact(
                PatientBooking.SlotStart,
                "yyyy-MM-ddTHH:mm",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var slotStart))
        {
            ModelState.AddModelError("PatientBooking.SlotStart", "Please select a valid available time slot.");
            await LoadDropdownsAsync();
            await LoadPatientSlotsAsync(ownPatient.Id);
            return Page();
        }

        if (DateOnly.FromDateTime(slotStart) != PatientBooking.Date)
        {
            ModelState.AddModelError("PatientBooking.SlotStart", "Selected time slot does not match the chosen date.");
            await LoadDropdownsAsync();
            await LoadPatientSlotsAsync(ownPatient.Id);
            return Page();
        }

        var result = await appointmentService.BookSlotAsync(
            new SlotBookingRequest(
                ownPatient.Id,
                PatientBooking.DoctorId,
                PatientBooking.ServiceId,
                slotStart,
                PatientBooking.Reason),
            isPatientActor: true,
            actor: User.GetActorLabel());

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not book appointment.");
            PatientBooking.SlotStart = string.Empty;
            await LoadDropdownsAsync();
            await LoadPatientSlotsAsync(ownPatient.Id);
            return Page();
        }

        TempData["StatusMessage"] =
            $"Appointment request submitted (Reference: {result.BookingReference}). Awaiting clinic confirmation.";
        if (!string.IsNullOrEmpty(result.Warning))
        {
            TempData["WarningMessage"] = result.Warning;
        }

        return RedirectToPage("./Index");
    }

    private async Task<Patient?> GetOwnPatientAsync()
    {
        var userId = User.GetUserId();
        return userId is null ? null : await patientService.GetByUserIdAsync(userId);
    }

    private async Task LoadPatientSlotsAsync(int patientId)
    {
        if (PatientBooking.ServiceId <= 0 || PatientBooking.DoctorId <= 0 || PatientBooking.Date == default)
        {
            PatientSlotsResult = null;
            return;
        }

        var service = await serviceCatalog.GetByIdAsync(PatientBooking.ServiceId);
        if (service is null || !service.IsActive)
        {
            PatientSlotsResult = new BookableSlotsResult(false, "Selected service is not active.", []);
            return;
        }

        PatientSlotsResult = await availabilityService.GetBookableSlotsAsync(
            PatientBooking.DoctorId,
            PatientBooking.Date,
            service.DurationMinutes,
            patientId: patientId,
            enforceBookingWindow: true);
    }

    private async Task LoadAvailabilityAsync()
    {
        var doctor = await doctorService.GetByIdAsync(Appointment.DoctorId);
        SelectedDoctorName = doctor?.FullName ?? $"Doctor #{Appointment.DoctorId}";
        SelectedDate = DateOnly.FromDateTime(Appointment.StartTime);
        AvailableSlots = await availabilityService.GetAvailableSlotsAsync(Appointment.DoctorId, SelectedDate);
        ShowAvailability = true;
    }

    private async Task LoadDropdownsAsync()
    {
        ActiveServices = await serviceCatalog.GetActiveAsync();
        var selectedServiceId = IsStaffOrAdmin ? Appointment.ClinicServiceId : (PatientBooking.ServiceId > 0 ? PatientBooking.ServiceId : (int?)null);
        ServiceOptions = new SelectList(
            ActiveServices.Select(s => new { s.Id, Label = $"{s.Name} ({s.DurationMinutes} min)" }),
            "Id", "Label", selectedServiceId);

        if (IsStaffOrAdmin)
        {
            var patients = await patientService.GetAllAsync();
            PatientOptions = new SelectList(
                patients.Select(p => new { p.Id, Label = $"{p.FirstName} {p.LastName} ({p.Email})" }),
                "Id", "Label", Appointment.PatientId);
        }

        var doctors = await doctorService.GetActiveAsync();
        var selectedDoctorId = IsStaffOrAdmin ? Appointment.DoctorId : PatientBooking.DoctorId;
        DoctorOptions = new SelectList(
            doctors.Select(d => new { d.Id, Label = $"{d.FullName} — {d.Specialization}" }),
            "Id", "Label", selectedDoctorId);
    }
}
