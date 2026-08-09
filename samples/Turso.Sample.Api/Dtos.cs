using Turso.Sample.Api.Entities;

namespace Turso.Sample.Api.Dtos;

/// <summary>Paged result returned by list queries.</summary>
public record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

// ---------------------------------------------------------------- Customer
public record CustomerDto(int Id, string FirstName, string LastName, string Email, DateTime CreatedAt);

/// <summary>Customer with its 1:1 profile and its order count (1:n).</summary>
public record CustomerDetailDto(CustomerDto Customer, CustomerProfileDto? Profile, int OrderCount);

public record CreateCustomerRequest(string FirstName, string LastName, string Email);
public record UpdateCustomerRequest(string FirstName, string LastName, string Email);

// ------------------------------------------------------ CustomerProfile (1:1)
public record CustomerProfileDto(int Id, int CustomerId, string Bio, string LoyaltyLevel, DateTime UpdatedAt);

public record CreateCustomerProfileRequest(int CustomerId, string Bio, string LoyaltyLevel);
public record UpdateCustomerProfileRequest(string Bio, string LoyaltyLevel);

// ---------------------------------------------------------------- Product
public record ProductDto(int Id, string Name, string Sku, decimal Price, int Stock);

public record CreateProductRequest(string Name, string Sku, decimal Price, int Stock);
public record UpdateProductRequest(string Name, string Sku, decimal Price, int Stock);

// ---------------------------------------------------------------- Order
public record OrderItemDto(int OrderId, int ProductId, string ProductName, int Quantity, decimal UnitPrice, decimal LineTotal);

public record OrderDto(int Id, string OrderNumber, int CustomerId, string CustomerName, DateTime OrderDate, string Status, decimal TotalAmount, int ItemCount);

/// <summary>Order with its line items and linked products (n:n through OrderItem).</summary>
public record OrderDetailDto(OrderDto Order, IReadOnlyList<OrderItemDto> Items);

public record CreateOrderItemRequest(int ProductId, int Quantity);
public record CreateOrderRequest(int CustomerId, IReadOnlyList<CreateOrderItemRequest> Items, OrderStatus? Status = null);
public record UpdateOrderRequest(OrderStatus Status);

public record UpdateOrderItemRequest(int Quantity);
