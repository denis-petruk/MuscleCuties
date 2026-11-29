<p align="center"><img src="services/static/assets/app-icon.png" width="96" height="96" alt="MuscleCuties app icon"></p>

# MuscleCuties

MuscleCuties is an iOS app for strength training and nutrition. A workout starts with a practical question: what can you do today, with the equipment, time and experience you have? The planner uses those inputs to preview a session. When it needs more information, it tells you what to fill in before you train.

**iOS · .NET MAUI · C# · ASP.NET Core · PostgreSQL · AWS Lambda**

**Join the closed beta** — email [deniska.petruk@icloud.com](mailto:deniska.petruk@icloud.com?subject=MuscleCuties%20closed%20beta) to request an invitation.

## Follow a workout through the code

| Step | Where to look | What to look for |
| --- | --- | --- |
| 1. Request a preview | [Workout planning endpoints](services/MuscleCuties.Server/Workout/Planning/WorkoutPlanningEndpointMappings.cs) | The HTTP boundary between the iOS app and the planning service. |
| 2. Decide what is feasible | [Strength plan preview rule](src/MuscleCuties.Core/Domain/Workout/Planning/StrengthPlanPreviewRule.cs) | How equipment, available time and exercise familiarity shape the result. Missing inputs and a limited plan have distinct outcomes. |
| 3. Isolate the user's data | [PostgreSQL tenant context](src/MuscleCuties.Infrastructure.PostgreSql/Persistence/PostgresTenantContext.cs) | How the persistence layer identifies the user for a database operation. |

## System design

The iOS client and API share [request and response types](src/MuscleCuties.Contracts). The API delegates workflows to [UseCases](src/MuscleCuties.UseCases), which calls the domain and defines the interfaces it needs for storage. PostgreSQL adapters implement those interfaces. That boundary lets the same planning rules run independently of HTTP and database access.

On the client, the [nutrition presentation mapper](src/MuscleCuties.UI/Services/Nutrition/NutritionPresentationMapper.cs) translates nutrition data for the interface. The app supports English and Russian. HealthKit access is read-only.

## Explore locally

Open [MuscleCuties.slnx](MuscleCuties.slnx) with the .NET 10 SDK. To explore the planner on its own, build the domain project from the repository root:

```sh
dotnet build src/MuscleCuties.Core/MuscleCuties.Core.csproj -c Release
```

The [iOS client](src/MuscleCuties.UI) requires macOS, Xcode and the MAUI iOS workload. Running the [API](services/MuscleCuties.Server) also requires PostgreSQL and local authentication configuration.
