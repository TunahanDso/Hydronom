using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hydronom.AI.Orchestration;
using Hydronom.AI.Policies;
using Hydronom.Core.Domain.AI;

namespace Hydronom.Runtime.AI
{
    /// <summary>
    /// Runtime tarafÄ±nda Hydronom.AI orkestratÃ¶rÃ¼nÃ¼ Ã§alÄ±ÅŸtÄ±ran kÃ¶prÃ¼.
    /// Åimdilik yalnÄ±zca Suggest Mode Ã¼zerinden plan Ã¼retir.
    /// Tool execution yapmaz; sadece plan alÄ±r ve runtime'a geri verir.
    /// </summary>
    public sealed class AiGateway
    {
        private readonly AiRuntimeOrchestrator _orchestrator;
        private readonly string _provider;
        private readonly ToolRegistry _toolRegistry;

        public AiGateway(IAiClient client, ToolRegistry toolRegistry)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(toolRegistry);

            _orchestrator = new AiRuntimeOrchestrator(client);
            _provider = client.GetType().Name;
            _toolRegistry = toolRegistry;
        }

        public async Task<MissionPlan> SuggestPlanAsync(
            string goal,
            IReadOnlyList<AiMessage>? extraContext,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(goal))
                throw new ArgumentException("Goal boÅŸ olamaz.", nameof(goal));

            goal = goal.Trim();

            var policy = SafetyPolicy.DefaultSuggest();
            var tools = _toolRegistry.GetAllToolSpecs();
            var context = BuildSuggestContext(goal, extraContext);

            Console.WriteLine("[AI] SuggestPlanAsync baÅŸladÄ±.");
            Console.WriteLine($"[AI] Goal: {goal}");
            Console.WriteLine($"[AI] Tool count: {tools.Count}");
            Console.WriteLine($"[AI] Context count: {context.Count}");

            var result = await _orchestrator
                .SuggestPlanAsync(context, tools, policy, AiAuthorityPolicy.SuggestOnly(), _provider, ct)
                .ConfigureAwait(false);
            if (!result.Safety.Allowed || !result.Safety.RequiresHumanApproval)
                throw new InvalidOperationException("Language-model advisory rejected by text validation.");
            var plan = result.Plan;

            Console.WriteLine($"[AI] Plan oluÅŸturuldu. Id={plan.Id}, Steps={plan.Steps.Count}");

            return plan;
        }

        private static IReadOnlyList<AiMessage> BuildSuggestContext(
            string goal,
            IReadOnlyList<AiMessage>? extraContext)
        {
            var context = new List<AiMessage>
            {
                AiMessage.System(
                    "You are HydronomAI. Return only a MissionPlan. " +
                    "Do not execute tools. " +
                    "If tools are needed, reference them clearly inside the plan steps."
                ),
                AiMessage.User($"Goal: {goal}")
            };

            if (extraContext is not null && extraContext.Count > 0)
            {
                foreach (var message in extraContext)
                {
                    if (message is not null)
                        context.Add(message);
                }
            }

            return context;
        }


    }
}
