using WeGotOne;

static class Program
{
    static int checks;

    static void Main()
    {
        var values = Map(1, 4, 2, 7);
        Check("mandatory quantities reserved", 15, Map(1, 2), Map(1, 2, 2, 2), values, 15);
        Check("mandatory quantities missing despite enough score", 7, Map(1, 2), Map(1, 1, 2, 2), values, null);
        Check("mandatory score already exceeds target", 5, Map(1, 2), Map(1, 3, 2, 2), values, 8);
        Check("exact score preferred over fewer items", 8, Map(), Map(1, 2, 2, 1), Map(1, 4, 2, 9), 8);
        Check("smallest overshoot", 10, Map(), Map(1, 3, 2, 2), values, 11);
        Check("insufficient total score", 12, Map(), Map(1, 1, 2, 1), values, null);
        Check("empty inventory", 1, Map(), Map(), values, null);
        Check("nonpositive score items ignored", 8, Map(), Map(1, 2, 2, 5), Map(1, 4, 2, 0), 8);
        Check("required nonpositive score item rejected", 8, Map(2, 1), Map(1, 2, 2, 5), Map(1, 4, 2, 0), null);
        Check("large score arithmetic", int.MaxValue, Map(), Map(1, 2), Map(1, int.MaxValue - 1), 2L * (int.MaxValue - 1));

        bool tieFound = BridgeBuildCostPolicy.TryCreateConsumePlan(
            8, Map(), Map(1, 2, 2, 1), Map(1, 4, 2, 8), out var tiePlan);
        Require(tieFound && tiePlan.Count == 1 && tiePlan[1] == 2, "existing lower-value tie preference");
        checks++;

        // Compare with all possible inventory subsets, independently of the policy's search strategy.
        var random = new Random(20261127);
        for (int example = 0; example < 2000; example++)
        {
            var generatedValues = Map(1, random.Next(1, 10), 2, random.Next(1, 10), 3, random.Next(1, 10));
            var inventory = Map(1, random.Next(5), 2, random.Next(5), 3, random.Next(5));
            var minimum = new Dictionary<int, int>();
            for (int id = 1; id <= 3; id++)
            {
                if (random.Next(3) == 0) minimum[id] = random.Next(1, 4);
            }
            int target = random.Next(1, 50);
            long? expected = ExhaustiveMinimum(target, minimum, inventory, generatedValues);
            Check($"exhaustive example {example}", target, minimum, inventory, generatedValues, expected);
        }

        Console.WriteLine($"PASS: {checks} bridge cost scenarios (including 2000 exhaustive comparisons).");
    }

    static Dictionary<int, int> Map(params int[] pairs)
    {
        var result = new Dictionary<int, int>();
        for (int i = 0; i < pairs.Length; i += 2) result.Add(pairs[i], pairs[i + 1]);
        return result;
    }

    static void Check(string name, int target, Dictionary<int, int> minimum,
        Dictionary<int, int> inventory, Dictionary<int, int> values, long? expected)
    {
        checks++;
        bool found = BridgeBuildCostPolicy.TryCreateConsumePlan(target, minimum, inventory, values, out var plan);
        Require(found == expected.HasValue, $"{name}: feasibility");
        if (!found)
        {
            Require(plan == null, $"{name}: failed plan must be null");
            return;
        }

        long score = 0;
        foreach (var entry in plan)
        {
            Require(entry.Value > 0 && entry.Value <= inventory[entry.Key], $"{name}: inventory bounds");
            score += (long)entry.Value * values[entry.Key];
        }
        foreach (var entry in minimum)
            Require(plan.TryGetValue(entry.Key, out int count) && count >= entry.Value, $"{name}: mandatory count");
        Require(score == expected, $"{name}: expected score {expected}, got {score}");
    }

    static long? ExhaustiveMinimum(int target, Dictionary<int, int> minimum,
        Dictionary<int, int> inventory, Dictionary<int, int> values)
    {
        long? best = null;
        for (int a = 0; a <= inventory[1]; a++)
        for (int b = 0; b <= inventory[2]; b++)
        for (int c = 0; c <= inventory[3]; c++)
        {
            int[] counts = { 0, a, b, c };
            if (minimum.Any(entry => counts[entry.Key] < entry.Value)) continue;
            long score = (long)a * values[1] + (long)b * values[2] + (long)c * values[3];
            if (score >= target && (!best.HasValue || score < best)) best = score;
        }
        return best;
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
