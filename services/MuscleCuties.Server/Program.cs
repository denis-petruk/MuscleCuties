using Amazon.Lambda.AspNetCoreServer.Hosting;
using MuscleCuties.Core.Domain.Nutrition.Planning;
using MuscleCuties.Server;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddAWSLambdaHosting(LambdaEventSource.HttpApi);
var app = ApiApplication.Build(builder);

// Reads the meal catalog while the host starts, so the first person to open the meal plan does not wait for it.
_ = Task.Run(() => MealPlanCatalog.Embedded.Recipes.Count);
await app.RunAsync();

/// <summary>The host's entry point, exposed as a partial type so the integration tests can start the real app.</summary>
public partial class Program;
