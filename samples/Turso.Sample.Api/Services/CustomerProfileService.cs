using Microsoft.EntityFrameworkCore;
using Turso.Sample.Api.Data;
using Turso.Sample.Api.Dtos;
using Turso.Sample.Api.Entities;

namespace Turso.Sample.Api.Services;

/// <summary>CRUD for CustomerProfile (1:1 relationship with Customer).</summary>
public class CustomerProfileService(AppDbContext db)
{
    public async Task<List<CustomerProfileDto>> ListAsync(int? customerId)
    {
        var query = db.CustomerProfiles.AsNoTracking();
        if (customerId.HasValue)
        {
            query = query.Where(p => p.CustomerId == customerId.Value);
        }

        return await query
            .OrderBy(p => p.Id)
            .Select(p => new CustomerProfileDto(p.Id, p.CustomerId, p.Bio, p.LoyaltyLevel, p.UpdatedAt))
            .ToListAsync();
    }

    public async Task<CustomerProfileDto?> GetByIdAsync(int id)
    {
        return await db.CustomerProfiles
            .AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new CustomerProfileDto(p.Id, p.CustomerId, p.Bio, p.LoyaltyLevel, p.UpdatedAt))
            .FirstOrDefaultAsync();
    }

    public async Task<CustomerProfileDto> CreateAsync(CreateCustomerProfileRequest request)
    {
        if (!await db.Customers.AnyAsync(c => c.Id == request.CustomerId))
        {
            throw new InvalidOperationException($"Customer {request.CustomerId} does not exist.");
        }

        if (await db.CustomerProfiles.AnyAsync(p => p.CustomerId == request.CustomerId))
        {
            throw new InvalidOperationException($"Customer {request.CustomerId} already has a profile (1:1 relationship).");
        }

        var profile = new CustomerProfile
        {
            CustomerId = request.CustomerId,
            Bio = request.Bio,
            LoyaltyLevel = request.LoyaltyLevel,
        };

        db.CustomerProfiles.Add(profile);
        await db.SaveChangesAsync();

        return new CustomerProfileDto(profile.Id, profile.CustomerId, profile.Bio, profile.LoyaltyLevel, profile.UpdatedAt);
    }

    public async Task<CustomerProfileDto?> UpdateAsync(int id, UpdateCustomerProfileRequest request)
    {
        var profile = await db.CustomerProfiles.FindAsync(id);
        if (profile is null)
        {
            return null;
        }

        profile.Bio = request.Bio;
        profile.LoyaltyLevel = request.LoyaltyLevel;
        profile.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync();

        return new CustomerProfileDto(profile.Id, profile.CustomerId, profile.Bio, profile.LoyaltyLevel, profile.UpdatedAt);
    }

    public async Task<bool> DeleteAsync(int id)
    {
        var profile = await db.CustomerProfiles.FindAsync(id);
        if (profile is null)
        {
            return false;
        }

        db.CustomerProfiles.Remove(profile);
        await db.SaveChangesAsync();
        return true;
    }
}
