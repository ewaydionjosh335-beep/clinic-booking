using System.ComponentModel.DataAnnotations;
using System.Globalization;
using ClinicBooking.Models;
using ClinicBooking.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace ClinicBooking.Pages.Appointments;

[Authorize(Roles = Roles.AdminStaffOrPatient)]
public class CreateModel(
    AppointmentService appointmentService,
    AvailabilityService availabilityService,
    PatientService patientService,
    DoctorService doctorService,
    ClinicServiceCatalog serviceCatalog,
    ClinicClock clock,
    WaitlistService? waitlistService = null,
    PackageService? packageService = null) : PageModel
{
    [BindProperty]
    public Appointment Appointment { get; set; } = new();

    [BindProperty]
    public PatientSlotBookingInput PatientBooking { get; set; } = new();

    [BindProperty]
    [StringLength(ServiceBookingRuleService.MaxOverrideReasonLength)]
    [Display(Name = "Rule Override Reason")]
    public string? RuleOverrideReason { get; set; }

    public SelectList? PatientOptions { get; private set; }
    public SelectList? AccountPatientOptions { get; private set; }
    public List<Patient> AccountPatients { get; private set; } = [];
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
    public List<EligiblePackageOption> EligiblePackages { get; private set; } = [];
    public bool CanJoinWaitlist { get; private set; }
    public DateOnly MinBookingDate => clock.Today;
    public DateOnly MaxBookingDate => clock.Today.AddDays(availabilityService.BookingWindowDays);
    public string NoticeLabel => AvailabilityService.FormatNoticeDuration(availabilityService.MinimumNoticeMinutes);
    public int BookingWindowDays => availabilityService.BookingWindowDays;

    public class PatientSlotBookingInput
    {
        [Display(Name = "Who is this for?")]
        public int PatientId { get; set; }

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

        [Display(Name = "Use My Package")]
        public int? PatientPackageId { get; set; }
    }

    public async Task<IActionResult> OnGetAsync(
        int? serviceId = null,
        int? doctorId = null,
        DateOnly? date = null,
        string? time = null,
        int? patientId = null)
    {
        IsStaffOrAdmin = User.IsStaffOrAdmin();
        Patient? selectedAccountPatient = null;

        if (!IsStaffOrAdmin)
        {
            AccountPatients = await GetAccountPatientsAsync();
            if (AccountPatients.Count == 0)
            {
                return Forbid();
            }

            if (patientId.HasValue)
            {
                selectedAccountPatient = AccountPatients.FirstOrDefault(p => p.Id == patientId.Value);
                if (selectedAccountPatient is null)
                {
                    return Forbid();
                }
            }
            else
            {
                selectedAccountPatient = AccountPatients[0];
            }

            Appointment.PatientId = selectedAccountPatient.Id;
            PatientBooking.PatientId = selectedAccountPatient.Id;
            CurrentPatientName = FormatAccountPatientLabel(selectedAccountPatient);
        }

        var nextDay = clock.Today.AddDays(1);
        if (nextDay.DayOfWeek == DayOfWeek.Sunday)
        {
            nextDay = nextDay.AddDays(1);
        }

        if (IsStaffOrAdmin)
        {
            var targetDate = date ?? nextDay;
            var targetTime = new TimeOnly(9, 0);
            if (!string.IsNullOrWhiteSpace(time) &&
                TimeOnly.TryParseExact(time.Trim(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTime))
            {
                targetTime = parsedTime;
            }

            if (doctorId.HasValue && doctorId.Value > 0)
            {
                Appointment.DoctorId = doctorId.Value;
            }

            if (patientId.HasValue && patientId.Value > 0)
            {
                Appointment.PatientId = patientId.Value;
            }

            var defaultDuration = 30;
            if (serviceId.HasValue && serviceId.Value > 0)
            {
                var svc = await serviceCatalog.GetByIdAsync(serviceId.Value);
                if (svc is not null && svc.IsActive)
                {
                    Appointment.ClinicServiceId = svc.Id;
                    defaultDuration = svc.DurationMinutes;
                }
            }

            var startDateTime = targetDate.ToDateTime(targetTime);
            var clinicCloseDateTime = targetDate.ToDateTime(ScheduleService.ClinicClose);
            var endDateTime = startDateTime.AddMinutes(defaultDuration);
            if (endDateTime > clinicCloseDateTime && startDateTime < clinicCloseDateTime)
            {
                endDateTime = clinicCloseDateTime;
            }

            Appointment.StartTime = startDateTime;
            Appointment.EndTime = endDateTime;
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

        if (!IsStaffOrAdmin && PatientBooking.ServiceId > 0 && PatientBooking.DoctorId > 0 && selectedAccountPatient is not null)
        {
            await LoadPatientSlotsAsync(selectedAccountPatient.Id);
        }

        return Page();
    }

    public async Task<IActionResult> OnGetSlotsAsync(int serviceId, int doctorId, DateOnly date, int? patientId = null)
    {
        int? resolvedPatientId = null;
        if (!User.IsStaffOrAdmin())
        {
            var accountPatients = await GetAccountPatientsAsync();
            if (accountPatients.Count == 0)
            {
                return Forbid();
            }

            if (patientId.HasValue && patientId.Value > 0)
            {
                var target = accountPatients.FirstOrDefault(p => p.Id == patientId.Value);
                if (target is null)
                {
                    return Forbid();
                }
                resolvedPatientId = target.Id;
            }
            else
            {
                resolvedPatientId = accountPatients[0].Id;
            }
        }

        var service = await serviceCatalog.GetByIdAsync(serviceId);
        if (service is null || !service.IsActive)
        {
            return new JsonResult(new
            {
                available = false,
                canJoinWaitlist = false,
                message = "Please select an active service.",
                slots = Array.Empty<object>()
            });
        }

        var isPatientActor = !User.IsStaffOrAdmin();
        var result = await availabilityService.GetBookableSlotsAsync(
            doctorId,
            date,
            service.DurationMinutes,
            patientId: resolvedPatientId,
            enforceBookingWindow: true,
            clinicServiceId: serviceId,
            isPatientActor: isPatientActor);

        var canJoinWaitlist = !result.IsAvailable &&
            !result.IsRuleBlocked &&
            result.Slots.Count == 0 &&
            waitlistService is not null &&
            await waitlistService.CanJoinWaitlistAsync(doctorId, serviceId, date, resolvedPatientId);

        var effectiveNotice = ServiceBookingRuleService.GetEffectiveMinimumNoticeMinutes(service, availabilityService.MinimumNoticeMinutes);
        var effectiveMaxDays = ServiceBookingRuleService.GetEffectiveMaxAdvanceDays(service, availabilityService.BookingWindowDays);

        var eligiblePackages = isPatientActor && resolvedPatientId.HasValue && packageService is not null
            ? await packageService.GetEligibleForBookingAsync(resolvedPatientId.Value, serviceId)
            : [];

        return new JsonResult(new
        {
            available = result.IsAvailable,
            isRuleBlocked = result.IsRuleBlocked,
            canJoinWaitlist,
            message = result.Message,
            serviceName = service.Name,
            durationMinutes = service.DurationMinutes,
            autoConfirm = service.ApprovalMode == ServiceApprovalMode.AutoConfirm,
            effectiveNoticeLabel = AvailabilityService.FormatNoticeDuration(effectiveNotice),
            effectiveMaxDays,
            effectiveMaxDate = clock.Today.AddDays(effectiveMaxDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            eligiblePackages = eligiblePackages.Select(p => new
            {
                id = p.Id,
                label = p.DisplayLabel
            }),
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

        // Staff / Admin booking flow: keep only Appointment.* and RuleOverrideReason ModelState keys.
        foreach (var key in ModelState.Keys.Where(k =>
            !k.StartsWith($"{nameof(Appointment)}.", StringComparison.Ordinal) &&
            !string.Equals(k, nameof(RuleOverrideReason), StringComparison.Ordinal)).ToList())
        {
            ModelState.Remove(key);
        }

        if (!ModelState.IsValid)
        {
            await LoadDropdownsAsync();
            return Page();
        }

        var result = await appointmentService.CreateAsync(
            Appointment,
            isPatientActor: false,
            actor: User.GetActorLabel(),
            ruleOverrideReason: RuleOverrideReason);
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

    public async Task<IActionResult> OnPostJoinWaitlistAsync()
    {
        IsStaffOrAdmin = User.IsStaffOrAdmin();
        if (IsStaffOrAdmin || waitlistService is null)
        {
            return Forbid();
        }

        AccountPatients = await GetAccountPatientsAsync();
        if (AccountPatients.Count == 0)
        {
            return Forbid();
        }

        var selectedPatient = ResolveAuthorizedPatient(PatientBooking.PatientId);
        if (selectedPatient is null)
        {
            return Forbid();
        }

        PatientBooking.PatientId = selectedPatient.Id;
        CurrentPatientName = FormatAccountPatientLabel(selectedPatient);

        foreach (var key in ModelState.Keys.Where(k => !k.StartsWith($"{nameof(PatientBooking)}.", StringComparison.Ordinal)).ToList())
        {
            ModelState.Remove(key);
        }
        ModelState.Remove($"{nameof(PatientBooking)}.{nameof(PatientSlotBookingInput.SlotStart)}");

        if (!ModelState.IsValid)
        {
            await LoadDropdownsAsync();
            await LoadPatientSlotsAsync(selectedPatient.Id);
            return Page();
        }

        var joinResult = await waitlistService.JoinAsync(
            selectedPatient.Id,
            PatientBooking.DoctorId,
            PatientBooking.ServiceId,
            PatientBooking.Date,
            PatientBooking.Reason);

        if (!joinResult.Success)
        {
            ModelState.AddModelError(string.Empty, joinResult.Error ?? "Could not join waitlist.");
            await LoadDropdownsAsync();
            await LoadPatientSlotsAsync(selectedPatient.Id);
            return Page();
        }

        TempData["StatusMessage"] = $"Joined the waitlist for {PatientBooking.Date:yyyy-MM-dd}. You will be notified if a matching slot opens.";
        return RedirectToPage("/Waitlist/Index");
    }

    private async Task<IActionResult> HandlePatientPostAsync()
    {
        AccountPatients = await GetAccountPatientsAsync();
        if (AccountPatients.Count == 0)
        {
            return Forbid();
        }

        var targetPatient = ResolveAuthorizedPatient(PatientBooking.PatientId);
        if (targetPatient is null)
        {
            return Forbid();
        }

        PatientBooking.PatientId = targetPatient.Id;
        CurrentPatientName = FormatAccountPatientLabel(targetPatient);

        // Never trust Appointment.* or unprefixed fallback keys on the patient slot flow.
        foreach (var key in ModelState.Keys.Where(k => !k.StartsWith($"{nameof(PatientBooking)}.", StringComparison.Ordinal)).ToList())
        {
            ModelState.Remove(key);
        }

        if (!ModelState.IsValid)
        {
            await LoadDropdownsAsync();
            await LoadPatientSlotsAsync(targetPatient.Id);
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
            await LoadPatientSlotsAsync(targetPatient.Id);
            return Page();
        }

        if (DateOnly.FromDateTime(slotStart) != PatientBooking.Date)
        {
            ModelState.AddModelError("PatientBooking.SlotStart", "Selected time slot does not match the chosen date.");
            await LoadDropdownsAsync();
            await LoadPatientSlotsAsync(targetPatient.Id);
            return Page();
        }

        var result = await appointmentService.BookSlotAsync(
            new SlotBookingRequest(
                targetPatient.Id,
                PatientBooking.DoctorId,
                PatientBooking.ServiceId,
                slotStart,
                PatientBooking.Reason,
                PatientBooking.PatientPackageId),
            isPatientActor: true,
            actor: User.GetActorLabel());

        if (!result.Success)
        {
            ModelState.AddModelError(string.Empty, result.Error ?? "Could not book appointment.");
            PatientBooking.SlotStart = string.Empty;
            await LoadDropdownsAsync();
            await LoadPatientSlotsAsync(targetPatient.Id);
            return Page();
        }

        TempData["StatusMessage"] = result.ResultingStatus == AppointmentStatus.Confirmed
            ? $"Appointment confirmed (Reference: {result.BookingReference})."
            : $"Appointment request submitted (Reference: {result.BookingReference}). Awaiting clinic confirmation.";
        if (!string.IsNullOrEmpty(result.Warning))
        {
            TempData["WarningMessage"] = result.Warning;
        }

        return RedirectToPage("./Index");
    }

    private Patient? ResolveAuthorizedPatient(int requestedPatientId)
    {
        if (AccountPatients.Count == 0)
        {
            return null;
        }

        if (requestedPatientId <= 0)
        {
            return AccountPatients[0];
        }

        return AccountPatients.FirstOrDefault(p => p.Id == requestedPatientId);
    }

    private static string FormatAccountPatientLabel(Patient patient) =>
        patient.IsDependent
            ? $"{patient.FirstName} {patient.LastName} ({patient.Relationship ?? "Dependent"})"
            : $"{patient.FirstName} {patient.LastName} (Myself)";

    private async Task<List<Patient>> GetAccountPatientsAsync()
    {
        var userId = User.GetUserId();
        return userId is null ? [] : await patientService.GetAccountPatientsAsync(userId);
    }

    private async Task LoadPatientSlotsAsync(int patientId)
    {
        if (PatientBooking.ServiceId <= 0 || packageService is null)
        {
            EligiblePackages = [];
        }
        else
        {
            EligiblePackages = await packageService.GetEligibleForBookingAsync(patientId, PatientBooking.ServiceId);
        }

        if (PatientBooking.ServiceId <= 0 || PatientBooking.DoctorId <= 0 || PatientBooking.Date == default)
        {
            PatientSlotsResult = null;
            CanJoinWaitlist = false;
            return;
        }

        var service = await serviceCatalog.GetByIdAsync(PatientBooking.ServiceId);
        if (service is null || !service.IsActive)
        {
            PatientSlotsResult = new BookableSlotsResult(false, "Selected service is not active.", []);
            CanJoinWaitlist = false;
            return;
        }

        PatientSlotsResult = await availabilityService.GetBookableSlotsAsync(
            PatientBooking.DoctorId,
            PatientBooking.Date,
            service.DurationMinutes,
            patientId: patientId,
            enforceBookingWindow: true,
            clinicServiceId: PatientBooking.ServiceId,
            isPatientActor: true);

        CanJoinWaitlist = !PatientSlotsResult.IsAvailable &&
            !PatientSlotsResult.IsRuleBlocked &&
            PatientSlotsResult.Slots.Count == 0 &&
            waitlistService is not null &&
            await waitlistService.CanJoinWaitlistAsync(
                PatientBooking.DoctorId,
                PatientBooking.ServiceId,
                PatientBooking.Date,
                patientId);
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
        ActiveServices = await serviceCatalog.GetActiveIndividualAsync();
        var selectedServiceId = IsStaffOrAdmin ? Appointment.ClinicServiceId : (PatientBooking.ServiceId > 0 ? PatientBooking.ServiceId : (int?)null);
        ServiceOptions = new SelectList(
            ActiveServices.Select(s => new { s.Id, Label = $"{s.Name} ({s.DurationMinutes} min)" }),
            "Id", "Label", selectedServiceId);

        if (IsStaffOrAdmin)
        {
            var patients = await patientService.GetAllAsync();
            PatientOptions = new SelectList(
                patients.Select(p => new
                {
                    p.Id,
                    Label = p.IsDependent
                        ? $"{p.FirstName} {p.LastName} ({p.Relationship ?? "Dependent"} — {p.GuardianUser?.Email ?? p.Email})"
                        : $"{p.FirstName} {p.LastName} ({p.Email})"
                }),
                "Id", "Label", Appointment.PatientId);
        }
        else if (AccountPatients.Count > 0)
        {
            AccountPatientOptions = new SelectList(
                AccountPatients.Select(p => new { p.Id, Label = FormatAccountPatientLabel(p) }),
                "Id", "Label", PatientBooking.PatientId);
        }

        var doctors = await doctorService.GetActiveAsync();
        var selectedDoctorId = IsStaffOrAdmin ? Appointment.DoctorId : PatientBooking.DoctorId;
        DoctorOptions = new SelectList(
            doctors.Select(d => new { d.Id, Label = $"{d.FullName} — {d.Specialization}" }),
            "Id", "Label", selectedDoctorId);
    }
}
