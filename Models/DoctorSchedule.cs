using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public class DoctorSchedule
{
    public int Id { get; set; }

    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }

    public DayOfWeek DayOfWeek { get; set; }

    public bool IsWorkingDay { get; set; } = true;

    [Display(Name = "Start Time")]
    public TimeOnly StartTime { get; set; } = new(8, 0);

    [Display(Name = "End Time")]
    public TimeOnly EndTime { get; set; } = new(17, 0);

    [Display(Name = "Break Start")]
    public TimeOnly? BreakStartTime { get; set; }

    [Display(Name = "Break End")]
    public TimeOnly? BreakEndTime { get; set; }
}
