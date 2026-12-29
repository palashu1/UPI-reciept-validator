using UPI_reciept_validator.Services;

var builder = WebApplication.CreateBuilder(args);

// 1. Services Registration
builder.Services.AddControllers();
builder.Services.AddScoped<IReceiptVerificationService, ReceiptVerificationService>();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// 2. CORS Policy (Frontend apps ko API access dene ke liye)
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy.AllowAnyOrigin()
              .AllowAnyHeader()
              .AllowAnyMethod();
    });
});

var app = builder.Build();

// 3. HTTP Request Pipeline (Exact Recommended Ordering)
app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "UPI Receipt Validator API v1");
    c.RoutePrefix = string.Empty; // Root URL (/) par seedha Swagger khulega
});

app.UseCors("AllowFrontend");
app.UseAuthorization();

app.MapControllers();

app.Run();
