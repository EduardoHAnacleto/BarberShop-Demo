using BarberShop.Application.Interfaces;

namespace BarberShop.Application.Services;

public class AppointmentAccessService : IAppointmentAccessService
{
    private readonly IUnitOfWork _uow;
    private readonly IBookingTokenService _bookingTokens;

    public AppointmentAccessService(IUnitOfWork uow, IBookingTokenService bookingTokens)
    {
        _uow = uow;
        _bookingTokens = bookingTokens;
    }

    public async Task<bool> CanViewCustomerAsync(int callerUserId, bool isAdmin, int customerId)
    {
        if (isAdmin) return true;

        var user = await _uow.Users.GetByIdAsync(callerUserId);
        return user?.CustomerId == customerId;
    }

    public async Task<bool> CanViewWorkerAsync(int callerUserId, bool isAdmin, int workerId)
    {
        if (isAdmin) return true;

        var user = await _uow.Users.GetByIdAsync(callerUserId);
        return user?.WorkerId == workerId;
    }

    public async Task<bool> CanMutateAsync(
        int callerUserId, bool isAdmin, IEnumerable<int> appointmentIds)
    {
        if (isAdmin) return true;

        var user = await _uow.Users.GetByIdAsync(callerUserId);
        if (user == null) return false;

        // A caller may act on an appointment only if they own it: clients as
        // the appointment's customer, workers as the assigned worker. The whole
        // batch must be owned — a single foreign id denies the request.
        foreach (var id in appointmentIds)
        {
            var appointment = await _uow.Appointments.GetByIdAsync(id);
            if (appointment == null)
                return false;

            var ownsAsCustomer = user.CustomerId.HasValue
                && appointment.CustomerId == user.CustomerId.Value;
            var ownsAsWorker = user.WorkerId.HasValue
                && appointment.WorkerId == user.WorkerId.Value;

            if (!ownsAsCustomer && !ownsAsWorker)
                return false;
        }

        return true;
    }

    public async Task<bool> CanChangeStatusAsync(int callerUserId, bool isAdmin, int appointmentId)
    {
        if (isAdmin) return true;

        // The status is the shop's record of what happened, and other things
        // are built on it: Completed counts as revenue and as a loyalty visit,
        // and is what makes an appointment reviewable. So it is the barber's
        // to set, not the customer's — owning the booking as its customer
        // lets you reschedule or cancel it, not declare it done.
        var user = await _uow.Users.GetByIdAsync(callerUserId);
        if (user?.WorkerId is not { } workerId) return false;

        var appointment = await _uow.Appointments.GetByIdAsync(appointmentId);
        return appointment?.WorkerId == workerId;
    }

    public async Task<bool> IsStaffAsync(int? callerUserId, bool isAdmin)
    {
        if (isAdmin) return true;
        if (callerUserId is not { } userId) return false;

        var user = await _uow.Users.GetByIdAsync(userId);
        return user?.WorkerId is not null;
    }

    public async Task<bool> CanBookForCustomerAsync(
        int? callerUserId, bool isAdmin, int customerId, string? bookingToken)
    {
        // The booking endpoints are anonymous, for the public /book flow, and
        // they used to book for whatever CustomerId the body named. So anyone
        // could put a booking on a stranger's record — whose reminder emails
        // then went to the stranger — and, since the response echoes the
        // customer's name, learn every customer's name by trying ids in turn.
        //
        // Staff book for whoever is at the counter or on the phone.
        if (isAdmin) return true;

        if (callerUserId is { } userId)
        {
            var user = await _uow.Users.GetByIdAsync(userId);

            if (user?.WorkerId is not null)
                return true;

            // A client booking for themselves, from /book or the portal.
            if (user?.CustomerId == customerId)
                return true;
        }

        // Anyone else is booking for a customer they have just created: the
        // /book flow adds the visitor's details first (POST /api/customers),
        // and the token that call returned shows these are those details.
        // A signed-in user with no linked customer takes this path too.
        return _bookingTokens.IsValidFor(bookingToken, customerId);
    }
}
