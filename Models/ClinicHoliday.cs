using System.ComponentModel.DataAnnotations;

namespace ClinicBooking.Models;

public class ClinicHoliday
{
    public int Id { get; set; }

    [Required]
    public DateOnly Date { get; set; }

    [Required, StringLength(150)]
    public string Name { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }
}
