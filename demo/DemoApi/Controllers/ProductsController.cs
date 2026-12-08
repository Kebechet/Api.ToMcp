using Microsoft.AspNetCore.Mvc;
using DemoApi.Models;
using Api.ToMcp.Abstractions;

namespace DemoApi.Controllers;

[ApiController]
[Route("api/[controller]")]
[McpToolset(DemoMcp.CatalogToolset)]
public class ProductsController : ControllerBase
{
    private static readonly List<Product> _products = new()
    {
        new Product { Id = Guid.Parse("a1b2c3d4-e5f6-7890-abcd-ef1234567890"), Name = "Laptop", Price = 999.99m, Category = "Electronics", Description = "A powerful laptop" },
        new Product { Id = Guid.Parse("b2c3d4e5-f6a7-8901-bcde-f12345678901"), Name = "Headphones", Price = 149.99m, Category = "Electronics", Description = "Wireless headphones" },
        new Product { Id = Guid.Parse("c3d4e5f6-a7b8-9012-cdef-123456789012"), Name = "Coffee Mug", Price = 12.99m, Category = "Kitchen", Description = "A nice coffee mug" }
    };

    /// <summary>
    /// Gets all products with optional category filter.
    /// </summary>
    /// <param name="category">Optional category name to filter products by.</param>
    [HttpGet]
    public Task<IEnumerable<Product>> GetAll([FromQuery] string? category = null)
    {
        var products = category is null
            ? _products
            : _products.Where(p => p.Category.Equals(category, StringComparison.OrdinalIgnoreCase));

        return Task.FromResult(products);
    }

    /// <summary>
    /// Gets a product by its unique identifier.
    /// </summary>
    /// <param name="id">The unique identifier of the product to retrieve.</param>
    [HttpGet("{id:guid}")]
    public Task<ActionResult<Product>> GetById(Guid id)
    {
        var product = _products.FirstOrDefault(p => p.Id == id);
        if (product is null)
            return Task.FromResult<ActionResult<Product>>(NotFound());

        return Task.FromResult<ActionResult<Product>>(product);
    }

    /// <summary>
    /// Gets the cheapest product in a category, or nothing when the category has no products.
    /// </summary>
    /// <param name="category">Category name to search, such as Electronics or Kitchen.</param>
    [HttpGet("cheapest")]
    public Task<ActionResult<Product>> GetCheapest([FromQuery] string category)
    {
        var product = _products
            .Where(p => p.Category.Equals(category, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.Price)
            .FirstOrDefault();
        if (product is null)
            return Task.FromResult<ActionResult<Product>>(NoContent());

        return Task.FromResult<ActionResult<Product>>(product);
    }

    /// <summary>
    /// Adds a review of a product. The review comes as a form, and the request may carry an Idempotency-Key header.
    /// </summary>
    /// <param name="id">The unique identifier of the product to review.</param>
    /// <param name="review">The review: a rating and a comment.</param>
    /// <param name="idempotencyKey">A key that identifies this request, returned with the stored review.</param>
    [HttpPost("{id:guid}/reviews")]
    public ActionResult<StoredReview> AddReview(Guid id, [FromForm] ProductReview review, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null)
    {
        if (_products.All(p => p.Id != id))
            return NotFound();

        return new StoredReview
        {
            ProductId = id,
            Rating = review.Rating,
            Comment = review.Comment,
            IdempotencyKey = idempotencyKey
        };
    }

    /// <summary>
    /// Creates a new product.
    /// </summary>
    [HttpPost]
    public Task<Product> Create([FromBody] CreateProductRequest request)
    {
        var product = new Product
        {
            Id = Guid.NewGuid(),
            Name = request.Name,
            Price = request.Price,
            Description = request.Description,
            Category = request.Category
        };

        _products.Add(product);
        return Task.FromResult(product);
    }

    /// <summary>
    /// Deletes a product. This action is explicitly ignored from MCP exposure.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [McpIgnore]
    public Task<ActionResult> Delete(Guid id)
    {
        var product = _products.FirstOrDefault(p => p.Id == id);
        if (product is null)
            return Task.FromResult<ActionResult>(NotFound());

        _products.Remove(product);
        return Task.FromResult<ActionResult>(NoContent());
    }
}
