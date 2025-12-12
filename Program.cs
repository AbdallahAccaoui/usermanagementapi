using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Thread-safe user store
var users = new ConcurrentDictionary<int, User>();
var nextId = 1;

// --------------------------------------
// Validation Helper
// --------------------------------------
static List<string> Validate(object obj)
{
    var validationContext = new ValidationContext(obj);
    var results = new List<ValidationResult>();
    Validator.TryValidateObject(obj, validationContext, results, true);

    return results.Select(r => r.ErrorMessage!).ToList();
}

app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseMiddleware<TokenValidationMiddleware>();
app.UseMiddleware<RequestLoggingMiddleware>();

// Example endpoint that throws
app.MapGet("/boom", () =>
{
    throw new Exception("Something exploded!");
});

// GET: List users (with optional pagination)
app.MapGet("/users", (int? page, int? size) =>
{
    var pageNumber = page ?? 1;
    var pageSize = size ?? 50;

    var items = users.Values
                     .Skip((pageNumber - 1) * pageSize)
                     .Take(pageSize);

    return Results.Ok(items);
});

// GET: User by ID
app.MapGet("/users/{id}", (int id) =>
{
    if (!users.TryGetValue(id, out var user))
        return Results.NotFound(new { message = "User not found" });

    return Results.Ok(user);
});

// POST: Add new user
app.MapPost("/users", (UserInput model) =>
{
    try
    {
        // Validate the input model
        var validationResults = Validate(model);
        if (validationResults.Any())
            return Results.BadRequest(validationResults);

        var newUser = new User
        {
            Id = Interlocked.Increment(ref nextId),
            Name = model.Name!,
            Email = model.Email!
        };

        users[newUser.Id] = newUser;

        return Results.Created($"/users/{newUser.Id}", newUser);
    }
    catch (Exception ex)
    {
        return Results.Problem(detail: ex.Message, statusCode: 500);
    }
});

// PUT: Update user
app.MapPut("/users/{id}", (int id, UserInput model) =>
{
    try
    {
        if (!users.ContainsKey(id))
            return Results.NotFound(new { message = "User not found" });

        var errors = Validate(model);
        if (errors.Any())
            return Results.BadRequest(errors);

        users[id] = new User
        {
            Id = id,
            Name = model.Name!,
            Email = model.Email!
        };

        return Results.Ok(users[id]);
    }
    catch (Exception ex)
    {
        return Results.Problem(detail: ex.Message, statusCode: 500);
    }
});

// DELETE: Remove user
app.MapDelete("/users/{id}", (int id) =>
{
    if (!users.TryRemove(id, out _))
        return Results.NotFound(new { message = "User not found" });

    return Results.NoContent();
});

app.Run();

// --------------------------------------
// Models
// --------------------------------------

record User
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
}

record UserInput
{
    [Required]
    public string? Name { get; set; }

    [Required]
    [EmailAddress]
    public string? Email { get; set; }
}

public class RequestLoggingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RequestLoggingMiddleware> _logger;

    public RequestLoggingMiddleware(RequestDelegate next, ILogger<RequestLoggingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var method = context.Request.Method;
        var path = context.Request.Path;

        await _next(context); // Call next middleware

        var statusCode = context.Response.StatusCode;

        _logger.LogInformation("HTTP {Method} {Path} -> {StatusCode}",
            method, path, statusCode);
    }
}

public class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context); // Continue pipeline
        }
        catch (Exception ex)
        {
            // Log exception details
            _logger.LogError(ex, "Unhandled exception occurred.");

            // Prepare JSON error response
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/json";

            var error = new
            {
                error = "Internal server error.",
                detail = ex.Message   // Remove this if you don't want to expose exception message
            };

            await context.Response.WriteAsJsonAsync(error);
        }
    }
}

public class TokenValidationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<TokenValidationMiddleware> _logger;

    public TokenValidationMiddleware(RequestDelegate next, ILogger<TokenValidationMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var authHeader = context.Request.Headers["Authorization"].ToString();

        if (string.IsNullOrWhiteSpace(authHeader) || !authHeader.StartsWith("Bearer "))
        {
            _logger.LogWarning("Missing or invalid Authorization header.");
            await UnauthorizedResponse(context);
            return;
        }

        var token = authHeader["Bearer ".Length..].Trim();

        // ---- Token Validation Logic ----
        // Replace with your actual validation logic (JWT / custom token)
        if (!ValidateToken(token))
        {
            _logger.LogWarning("Invalid token provided.");
            await UnauthorizedResponse(context);
            return;
        }

        // Token valid → continue the pipeline
        await _next(context);
    }

    private bool ValidateToken(string token)
    {
        // Example hardcoded token validation
        // Replace with JWT validation using Microsoft.IdentityModel.Tokens
        return token == "my-secret-token"; 
    }

    private static Task UnauthorizedResponse(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "application/json";

        return context.Response.WriteAsJsonAsync(new
        {
            error = "Unauthorized",
            message = "Invalid or missing token."
        });
    }
}



