namespace BarberShop.Application.DTOs;

// Submitted by the client after a completed appointment.
public class ReviewRequestDTO
{
    public int AppointmentId { get; set; }
    public int Rating { get; set; }
    public string Comment { get; set; } = string.Empty;
}

// Returned to callers — denormalizes the names a list view needs so the
// front end never has to issue follow-up requests per review.
public class ReviewResponseDTO
{
    public int Id { get; set; }
    public int AppointmentId { get; set; }
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public int WorkerId { get; set; }
    public string WorkerName { get; set; } = string.Empty;
    public string ServiceName { get; set; } = string.Empty;
    public int Rating { get; set; }
    public string Comment { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

// A review as anyone but an admin sees it: what was said about which barber
// and service, not who said it. The reviews of a worker are an anonymous
// read, and returning ReviewResponseDTO there handed anyone every reviewer's
// full name and customer id. No page shows reviewers publicly; the admin
// moderation list, which does, reads the full DTO.
public class PublicReviewDTO
{
    public int Id { get; set; }
    public int WorkerId { get; set; }
    public string WorkerName { get; set; } = string.Empty;
    public string ServiceName { get; set; } = string.Empty;
    public int Rating { get; set; }
    public string Comment { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }

    public static PublicReviewDTO From(ReviewResponseDTO review) => new()
    {
        Id = review.Id,
        WorkerId = review.WorkerId,
        WorkerName = review.WorkerName,
        ServiceName = review.ServiceName,
        Rating = review.Rating,
        Comment = review.Comment,
        CreatedAt = review.CreatedAt,
    };
}

// Aggregate rating for one worker — used to render star badges without
// downloading every individual review.
public class WorkerRatingSummaryDTO
{
    public int WorkerId { get; set; }
    public double AverageRating { get; set; }
    public int ReviewCount { get; set; }
}
