using System;
using System.Collections.Generic;
using Game.Core.Board;
using Game.Core.Conditions;
using Game.Core.People;
using Game.Data.Board;
using Game.Data.Conditions;
using Game.Data.Levels;
using UnityEngine;

namespace Game.Editor
{
    public readonly struct DifficultyWeights
    {
        public readonly double ConditionWeight;
        public readonly double DependencyWeight;
        public readonly double MoveWeight;

        public static readonly DifficultyWeights Default = new(0.30, 0.30, 0.40);

        public DifficultyWeights(double conditionWeight, double dependencyWeight, double moveWeight)
        {
            ConditionWeight = conditionWeight;
            DependencyWeight = dependencyWeight;
            MoveWeight = moveWeight;
        }
    }

    public sealed class PersonDifficultyDetail
    {
        public string PersonName;
        public PersonTrait Trait;
        public double ExpectedValidSeatRatio;
        public double Tightness;
        public int? DependencyDepth;
        public bool InCycle;
        public string ConditionsSummary;
    }

    public sealed class LevelDifficultyReport
    {
        public string LevelName;
        public LevelDataSO Asset;

        public bool IsValid;
        public bool IsSolvable;
        public bool IsSolvableWithinMoves;
        public List<string> ValidationErrors = new();

        public int SeatCount;
        public int PersonCount;
        public int WaitCount;
        public int FoodCount;
        public int LevelMove;
        public int MinMoves;

        public double C;
        public double T;
        public double O;

        public double Dp;
        public double L;
        public double H;
        public double Y;
        public int MaxDependencyDepth;
        public int CyclePersonCount;

        public double M;
        public double Bt;
        public double R;

        public double Difficulty;

        public List<PersonDifficultyDetail> PersonDetails = new();

        public string StatusText
        {
            get
            {
                if (!IsValid)
                    return "Invalid";
                if (!IsSolvable)
                    return "Unsolvable";
                if (!IsSolvableWithinMoves)
                    return "Unsolvable under LevelMove";
                return "Valid";
            }
        }
    }

    /// <summary>
    /// Computes the quantitative difficulty breakdown for a LevelDataSO using the
    /// hierarchical model: D = wC * C + wDp * Dp + wM * M (default 0.30 / 0.30 / 0.40).
    /// </summary>
    public static class LevelDifficultyAnalyzer
    {
        private static readonly Vector2Int[] FourDirs =
        {
            new(1, 0),
            new(-1, 0),
            new(0, 1),
            new(0, -1)
        };

        public static LevelDifficultyReport Analyze(LevelDataSO level, DifficultyWeights? customWeights = null)
        {
            DifficultyWeights weights = customWeights ?? DifficultyWeights.Default;
            var report = new LevelDifficultyReport
            {
                LevelName = level != null ? level.name : "(null)",
                Asset = level
            };

            if (level == null)
            {
                report.ValidationErrors.Add("LevelDataSO is null.");
                return report;
            }

            if (!level.Validate(report.ValidationErrors))
                return report;

            if (level.mainGrid == null)
            {
                report.ValidationErrors.Add("MainGrid is null.");
                return report;
            }

            Grid<CellDataSO> mainGrid = level.mainGrid;
            Vector2Int gridSize = mainGrid.GridSize;

            var seats = new List<Vector2Int>();
            var seatIndexMap = new Dictionary<Vector2Int, int>();
            var foods = new Dictionary<Vector2Int, Food>();

            for (int y = 0; y < gridSize.y; y++)
            {
                for (int x = 0; x < gridSize.x; x++)
                {
                    CellDataSO cell = mainGrid.Get(x, y);
                    if (cell == null)
                        continue;

                    var pos = new Vector2Int(x, y);
                    if (cell.type == CellType.Seat)
                    {
                        seatIndexMap[pos] = seats.Count;
                        seats.Add(pos);
                    }
                    else if (cell.type == CellType.Food)
                    {
                        foods[pos] = cell.food;
                    }
                }
            }

            int seatCount = seats.Count;
            List<LevelPersonConfig> persons = level.personConfigs ?? new List<LevelPersonConfig>();
            int personCount = persons.Count;
            int waitCount = 0;
            for (int i = 0; i < personCount; i++)
            {
                if (persons[i].gridId == GridId.WaitGrid)
                    waitCount++;
            }

            report.SeatCount = seatCount;
            report.PersonCount = personCount;
            report.WaitCount = waitCount;
            report.FoodCount = foods.Count;
            report.LevelMove = level.levelMove;

            if (personCount == 0 || seatCount == 0)
            {
                report.ValidationErrors.Add("Level must have at least 1 Seat and 1 Person.");
                return report;
            }

            if (personCount > seatCount)
            {
                report.ValidationErrors.Add($"Not enough seats: P={personCount} > S={seatCount}.");
                return report;
            }

            if (seatCount > 64)
            {
                report.ValidationErrors.Add($"Solver supports up to 64 seats (found {seatCount}).");
                return report;
            }

            // Build 4-directional adjacency
            var adjSeats = new List<int>[seatCount];
            var adjFoods = new HashSet<Food>[seatCount];
            for (int i = 0; i < seatCount; i++)
            {
                adjSeats[i] = new List<int>(4);
                adjFoods[i] = new HashSet<Food>();
                Vector2Int pos = seats[i];
                for (int d = 0; d < FourDirs.Length; d++)
                {
                    Vector2Int np = pos + FourDirs[d];
                    if (seatIndexMap.TryGetValue(np, out int neighborSeat))
                        adjSeats[i].Add(neighborSeat);
                    if (foods.TryGetValue(np, out Food neighborFood))
                        adjFoods[i].Add(neighborFood);
                }
            }

            var traits = new PersonTrait[personCount];
            for (int i = 0; i < personCount; i++)
                traits[i] = persons[i].definition.trait;

            // Validate required LikePerson target traits exist
            for (int i = 0; i < personCount; i++)
            {
                List<ConditionDataSO> conds = persons[i].conditions;
                if (conds == null)
                    continue;

                for (int c = 0; c < conds.Count; c++)
                {
                    ConditionDataSO cond = conds[c];
                    if (cond.target == ConditionTarget.Person && cond.type == ConditionType.Like)
                    {
                        int countOther = CountOtherWithTrait(traits, i, cond.targetTrait);
                        if (countOther == 0)
                        {
                            report.ValidationErrors.Add(
                                $"Person '{persons[i].definition.personName}' likes {cond.targetTrait}, but N_T = 0.");
                        }
                    }
                }
            }

            if (report.ValidationErrors.Count > 0)
                return report;

            report.IsValid = true;

            // 1. Condition Complexity: C = 0.80 * T + 0.20 * O
            double occupancy = (double)personCount / seatCount;
            double sumTightness = 0.0;

            for (int i = 0; i < personCount; i++)
            {
                LevelPersonConfig p = persons[i];
                List<ConditionDataSO> conds = p.conditions ?? new List<ConditionDataSO>();
                double sumQ = 0.0;

                for (int s = 0; s < seatCount; s++)
                {
                    int kx = adjSeats[s].Count;
                    double qSeat = 1.0;

                    for (int c = 0; c < conds.Count; c++)
                    {
                        ConditionDataSO cond = conds[c];
                        double qCond;

                        if (cond.target == ConditionTarget.Food)
                        {
                            if (cond.type == ConditionType.Like && cond.foodTarget == Food.Any)
                            {
                                qCond = 1.0;
                            }
                            else
                            {
                                bool hasFood = adjFoods[s].Contains(cond.foodTarget);
                                qCond = cond.type == ConditionType.Like
                                    ? (hasFood ? 1.0 : 0.0)
                                    : (hasFood ? 0.0 : 1.0);
                            }
                        }
                        else
                        {
                            int nT = CountOtherWithTrait(traits, i, cond.targetTrait);
                            double denom = Binomial(seatCount - 1, nT);
                            double pAdj = denom <= 0.0
                                ? 0.0
                                : 1.0 - (Binomial(seatCount - 1 - kx, nT) / denom);
                            qCond = cond.type == ConditionType.Like ? pAdj : (1.0 - pAdj);
                        }

                        qSeat *= qCond;
                    }

                    sumQ += qSeat;
                }

                double ri = sumQ / seatCount;
                double ti = 1.0 - ri;
                sumTightness += ti;

                var condNames = new List<string>(conds.Count);
                for (int c = 0; c < conds.Count; c++)
                    condNames.Add(conds[c].name);

                report.PersonDetails.Add(new PersonDifficultyDetail
                {
                    PersonName = p.definition.personName,
                    Trait = p.definition.trait,
                    ExpectedValidSeatRatio = ri,
                    Tightness = ti,
                    ConditionsSummary = condNames.Count > 0 ? string.Join("; ", condNames) : "(None)"
                });
            }

            double tightness = sumTightness / personCount;
            double condComplexity = 0.80 * tightness + 0.20 * occupancy;

            report.O = occupancy;
            report.T = tightness;
            report.C = condComplexity;

            // 2. Dependency Complexity: Dp = 0.25 * L + 0.30 * H + 0.45 * Y
            var likePersonTargets = new List<PersonTrait>[personCount];
            int totalLikePerson = 0;

            for (int i = 0; i < personCount; i++)
            {
                likePersonTargets[i] = new List<PersonTrait>();
                List<ConditionDataSO> conds = persons[i].conditions;
                if (conds == null)
                    continue;

                for (int c = 0; c < conds.Count; c++)
                {
                    ConditionDataSO cond = conds[c];
                    if (cond.target == ConditionTarget.Person && cond.type == ConditionType.Like)
                    {
                        likePersonTargets[i].Add(cond.targetTrait);
                        totalLikePerson++;
                    }
                }
            }

            double densityL = totalLikePerson / (2.0 * personCount);

            // Layered dependency depth
            var depth = new int?[personCount];
            for (int i = 0; i < personCount; i++)
            {
                if (likePersonTargets[i].Count == 0)
                    depth[i] = 0;
            }

            int currentLayer = 1;
            bool progressed = true;
            while (progressed)
            {
                progressed = false;
                var newlyAssigned = new List<int>();

                for (int i = 0; i < personCount; i++)
                {
                    if (depth[i].HasValue)
                        continue;

                    bool allSatisfied = true;
                    for (int tIdx = 0; tIdx < likePersonTargets[i].Count; tIdx++)
                    {
                        PersonTrait targetTrait = likePersonTargets[i][tIdx];
                        bool hasLowerLayerProvider = false;
                        for (int j = 0; j < personCount; j++)
                        {
                            if (j != i && traits[j] == targetTrait && depth[j].HasValue)
                            {
                                hasLowerLayerProvider = true;
                                break;
                            }
                        }

                        if (!hasLowerLayerProvider)
                        {
                            allSatisfied = false;
                            break;
                        }
                    }

                    if (allSatisfied)
                        newlyAssigned.Add(i);
                }

                if (newlyAssigned.Count > 0)
                {
                    for (int n = 0; n < newlyAssigned.Count; n++)
                        depth[newlyAssigned[n]] = currentLayer;
                    currentLayer++;
                    progressed = true;
                }
            }

            int dMax = 0;
            for (int i = 0; i < personCount; i++)
            {
                if (depth[i].HasValue && depth[i].Value > dMax)
                    dMax = depth[i].Value;
            }

            double depthH = (double)dMax / (dMax + 1.0);

            // Cycle detection via Tarjan's SCC on unresolved nodes
            bool[] inCycle = FindCycleMembers(personCount, depth, traits, likePersonTargets);
            int cycleCount = 0;
            for (int i = 0; i < personCount; i++)
            {
                report.PersonDetails[i].DependencyDepth = depth[i];
                report.PersonDetails[i].InCycle = inCycle[i];
                if (inCycle[i])
                    cycleCount++;
            }

            double cycleY = (double)cycleCount / personCount;
            double depComplexity = 0.25 * densityL + 0.30 * depthH + 0.45 * cycleY;

            report.L = densityL;
            report.H = depthH;
            report.Y = cycleY;
            report.MaxDependencyDepth = dMax;
            report.CyclePersonCount = cycleCount;
            report.Dp = depComplexity;

            // 3. Exact Solver for M* and Move Pressure: M = 0.70 * Bt + 0.30 * R
            int? minMoves = SolveMinMoves(seatCount, adjSeats, adjFoods, seatIndexMap, persons, traits);
            if (!minMoves.HasValue)
            {
                report.IsSolvable = false;
                report.ValidationErrors.Add("No valid win state exists (Unsolvable).");
                return report;
            }

            report.IsSolvable = true;
            report.MinMoves = minMoves.Value;
            report.IsSolvableWithinMoves = level.levelMove > 0 && minMoves.Value <= level.levelMove;

            if (!report.IsSolvableWithinMoves)
            {
                report.ValidationErrors.Add(
                    $"Unsolvable under LevelMove: M*={minMoves.Value} > LevelMove={level.levelMove}.");
            }

            double bt = level.levelMove > 0 ? (double)minMoves.Value / level.levelMove : 1.0;
            double r = Math.Max(0.0, Math.Min(1.0, (double)(minMoves.Value - waitCount) / personCount));
            double movePressure = 0.70 * bt + 0.30 * r;

            report.Bt = bt;
            report.R = r;
            report.M = movePressure;

            double totalD = weights.ConditionWeight * condComplexity
                          + weights.DependencyWeight * depComplexity
                          + weights.MoveWeight * movePressure;
            report.Difficulty = 100.0 * totalD;

            return report;
        }

        private static int CountOtherWithTrait(PersonTrait[] traits, int excludeIndex, PersonTrait targetTrait)
        {
            int count = 0;
            for (int j = 0; j < traits.Length; j++)
            {
                if (j != excludeIndex && traits[j] == targetTrait)
                    count++;
            }

            return count;
        }

        private static double Binomial(int n, int k)
        {
            if (k < 0 || k > n)
                return 0.0;
            if (k == 0 || k == n)
                return 1.0;
            if (k > n - k)
                k = n - k;

            double result = 1.0;
            for (int i = 1; i <= k; i++)
                result = result * (n - k + i) / i;
            return result;
        }

        private static bool[] FindCycleMembers(
            int personCount,
            int?[] depth,
            PersonTrait[] traits,
            List<PersonTrait>[] likeTargets)
        {
            var inCycle = new bool[personCount];
            var unresolved = new bool[personCount];
            for (int i = 0; i < personCount; i++)
                unresolved[i] = !depth[i].HasValue;

            var adj = new List<int>[personCount];
            for (int i = 0; i < personCount; i++)
            {
                adj[i] = new List<int>();
                if (!unresolved[i])
                    continue;

                for (int tIdx = 0; tIdx < likeTargets[i].Count; tIdx++)
                {
                    PersonTrait tt = likeTargets[i][tIdx];
                    for (int j = 0; j < personCount; j++)
                    {
                        if (j != i && unresolved[j] && traits[j] == tt && !adj[i].Contains(j))
                            adj[i].Add(j);
                    }
                }
            }

            int indexCounter = 0;
            var indices = new int[personCount];
            var lowLink = new int[personCount];
            var onStack = new bool[personCount];
            var stack = new Stack<int>();

            for (int i = 0; i < personCount; i++)
                indices[i] = -1;

            void StrongConnect(int v)
            {
                indices[v] = indexCounter;
                lowLink[v] = indexCounter;
                indexCounter++;
                stack.Push(v);
                onStack[v] = true;

                List<int> neighbors = adj[v];
                for (int n = 0; n < neighbors.Count; n++)
                {
                    int w = neighbors[n];
                    if (indices[w] == -1)
                    {
                        StrongConnect(w);
                        if (lowLink[w] < lowLink[v])
                            lowLink[v] = lowLink[w];
                    }
                    else if (onStack[w])
                    {
                        if (indices[w] < lowLink[v])
                            lowLink[v] = indices[w];
                    }
                }

                if (lowLink[v] == indices[v])
                {
                    var scc = new List<int>();
                    while (true)
                    {
                        int w = stack.Pop();
                        onStack[w] = false;
                        scc.Add(w);
                        if (w == v)
                            break;
                    }

                    if (scc.Count >= 2)
                    {
                        for (int s = 0; s < scc.Count; s++)
                            inCycle[scc[s]] = true;
                    }
                }
            }

            for (int i = 0; i < personCount; i++)
            {
                if (unresolved[i] && indices[i] == -1)
                    StrongConnect(i);
            }

            return inCycle;
        }

        private static int? SolveMinMoves(
            int seatCount,
            List<int>[] adjSeats,
            HashSet<Food>[] adjFoods,
            Dictionary<Vector2Int, int> seatIndexMap,
            List<LevelPersonConfig> persons,
            PersonTrait[] traits)
        {
            int personCount = persons.Count;
            var adjMask = new ulong[seatCount];
            for (int s = 0; s < seatCount; s++)
            {
                ulong m = 0UL;
                for (int n = 0; n < adjSeats[s].Count; n++)
                    m |= 1UL << adjSeats[s][n];
                adjMask[s] = m;
            }

            var likeTraits = new List<PersonTrait>[personCount];
            var hateTraits = new List<PersonTrait>[personCount];
            var baseDomains = new ulong[personCount];
            var startSeat = new int[personCount];
            bool allWait = true;

            for (int i = 0; i < personCount; i++)
            {
                likeTraits[i] = new List<PersonTrait>();
                hateTraits[i] = new List<PersonTrait>();
                List<ConditionDataSO> conds = persons[i].conditions ?? new List<ConditionDataSO>();

                for (int c = 0; c < conds.Count; c++)
                {
                    ConditionDataSO cond = conds[c];
                    if (cond.target == ConditionTarget.Person)
                    {
                        if (cond.type == ConditionType.Like)
                            likeTraits[i].Add(cond.targetTrait);
                        else
                            hateTraits[i].Add(cond.targetTrait);
                    }
                }

                ulong domain = 0UL;
                for (int s = 0; s < seatCount; s++)
                {
                    bool ok = true;
                    for (int c = 0; c < conds.Count; c++)
                    {
                        ConditionDataSO cond = conds[c];
                        if (cond.target != ConditionTarget.Food)
                            continue;
                        if (cond.type == ConditionType.Like && cond.foodTarget == Food.Any)
                            continue;

                        bool hasFood = adjFoods[s].Contains(cond.foodTarget);
                        if ((cond.type == ConditionType.Like && !hasFood) ||
                            (cond.type == ConditionType.Hate && hasFood))
                        {
                            ok = false;
                            break;
                        }
                    }

                    if (ok)
                        domain |= 1UL << s;
                }

                if (domain == 0UL)
                    return null;

                baseDomains[i] = domain;

                if (persons[i].gridId == GridId.MainGrid &&
                    seatIndexMap.TryGetValue(persons[i].position, out int ss))
                {
                    startSeat[i] = ss;
                    allWait = false;
                }
                else
                {
                    startSeat[i] = -1;
                }
            }

            var seatOcc = new int[seatCount];
            for (int s = 0; s < seatCount; s++)
                seatOcc[s] = -1;

            var personSeat = new int[personCount];
            for (int i = 0; i < personCount; i++)
                personSeat[i] = -1;

            int? bestMoves = null;
            int fullPlacedMask = (1 << personCount) - 1;

            int CalculateMoves()
            {
                if (allWait)
                    return personCount;

                int misplaced = 0;
                var startOcc = new Dictionary<int, int>(personCount);
                for (int i = 0; i < personCount; i++)
                {
                    if (startSeat[i] != -1)
                        startOcc[startSeat[i]] = i;
                    if (startSeat[i] != personSeat[i])
                        misplaced++;
                }

                var visited = new bool[personCount];
                int cycles = 0;

                for (int i = 0; i < personCount; i++)
                {
                    if (visited[i] || startSeat[i] == -1 || startSeat[i] == personSeat[i])
                        continue;

                    var path = new HashSet<int>();
                    int curr = i;
                    while (curr != -1 && !visited[curr])
                    {
                        path.Add(curr);
                        visited[curr] = true;
                        int nextSeat = personSeat[curr];
                        if (startOcc.TryGetValue(nextSeat, out int nextPerson))
                        {
                            if (path.Contains(nextPerson))
                            {
                                cycles++;
                                break;
                            }

                            curr = nextPerson;
                        }
                        else
                        {
                            curr = -1;
                        }
                    }
                }

                return misplaced - cycles;
            }

            bool CheckFinal()
            {
                for (int i = 0; i < personCount; i++)
                {
                    int s = personSeat[i];
                    List<int> neighbors = adjSeats[s];

                    for (int l = 0; l < likeTraits[i].Count; l++)
                    {
                        PersonTrait target = likeTraits[i][l];
                        bool found = false;
                        for (int n = 0; n < neighbors.Count; n++)
                        {
                            int occ = seatOcc[neighbors[n]];
                            if (occ != -1 && traits[occ] == target)
                            {
                                found = true;
                                break;
                            }
                        }

                        if (!found)
                            return false;
                    }

                    for (int h = 0; h < hateTraits[i].Count; h++)
                    {
                        PersonTrait target = hateTraits[i][h];
                        for (int n = 0; n < neighbors.Count; n++)
                        {
                            int occ = seatOcc[neighbors[n]];
                            if (occ != -1 && traits[occ] == target)
                                return false;
                        }
                    }
                }

                return true;
            }

            void Backtrack(int placedMask, ulong occMask, ulong[] domains)
            {
                if (placedMask == fullPlacedMask)
                {
                    if (CheckFinal())
                    {
                        int moves = CalculateMoves();
                        if (!bestMoves.HasValue || moves < bestMoves.Value)
                            bestMoves = moves;
                    }

                    return;
                }

                if (allWait && bestMoves.HasValue)
                    return;

                // Dynamic MRV
                int bestPerson = -1;
                int bestCount = int.MaxValue;
                for (int i = 0; i < personCount; i++)
                {
                    if ((placedMask & (1 << i)) != 0)
                        continue;

                    ulong d = domains[i] & ~occMask;
                    int cnt = PopCount(d);
                    if (cnt == 0)
                        return;

                    if (cnt < bestCount)
                    {
                        bestCount = cnt;
                        bestPerson = i;
                        if (cnt == 1)
                            break;
                    }
                }

                ulong candidates = domains[bestPerson] & ~occMask;
                PersonTrait myTrait = traits[bestPerson];
                List<PersonTrait> myHates = hateTraits[bestPerson];

                while (candidates != 0UL)
                {
                    ulong lsb = candidates & (~candidates + 1UL);
                    int seatIdx = TrailingZeroCount(lsb);
                    candidates ^= lsb;

                    seatOcc[seatIdx] = bestPerson;
                    personSeat[bestPerson] = seatIdx;
                    ulong newOcc = occMask | lsb;
                    int newPlaced = placedMask | (1 << bestPerson);

                    var newDomains = new ulong[personCount];
                    Array.Copy(domains, newDomains, personCount);

                    bool ok = true;
                    for (int j = 0; j < personCount; j++)
                    {
                        if ((newPlaced & (1 << j)) != 0)
                            continue;

                        ulong dj = newDomains[j] & ~newOcc;
                        if (hateTraits[j].Contains(myTrait) || myHates.Contains(traits[j]))
                            dj &= ~adjMask[seatIdx];

                        if (dj == 0UL)
                        {
                            ok = false;
                            break;
                        }

                        newDomains[j] = dj;
                    }

                    if (ok)
                    {
                        for (int pChk = 0; pChk < personCount; pChk++)
                        {
                            if ((newPlaced & (1 << pChk)) == 0 || likeTraits[pChk].Count == 0)
                                continue;

                            int ps = personSeat[pChk];
                            ulong am = adjMask[ps];
                            List<int> pNeighbors = adjSeats[ps];

                            for (int l = 0; l < likeTraits[pChk].Count; l++)
                            {
                                PersonTrait req = likeTraits[pChk][l];
                                bool satisfied = false;
                                for (int n = 0; n < pNeighbors.Count; n++)
                                {
                                    int occ = seatOcc[pNeighbors[n]];
                                    if (occ != -1 && traits[occ] == req)
                                    {
                                        satisfied = true;
                                        break;
                                    }
                                }

                                if (!satisfied)
                                {
                                    bool possible = false;
                                    for (int j = 0; j < personCount; j++)
                                    {
                                        if ((newPlaced & (1 << j)) == 0 &&
                                            traits[j] == req &&
                                            (newDomains[j] & am) != 0UL)
                                        {
                                            possible = true;
                                            break;
                                        }
                                    }

                                    if (!possible)
                                    {
                                        ok = false;
                                        break;
                                    }
                                }
                            }

                            if (!ok)
                                break;
                        }
                    }

                    if (ok)
                        Backtrack(newPlaced, newOcc, newDomains);

                    seatOcc[seatIdx] = -1;
                    personSeat[bestPerson] = -1;

                    if (allWait && bestMoves.HasValue)
                        return;
                }
            }

            Backtrack(0, 0UL, baseDomains);
            return bestMoves;
        }

        private static int PopCount(ulong value)
        {
            int count = 0;
            while (value != 0UL)
            {
                value &= value - 1UL;
                count++;
            }

            return count;
        }

        private static int TrailingZeroCount(ulong singleBit)
        {
            int index = 0;
            while ((singleBit & 1UL) == 0UL)
            {
                singleBit >>= 1;
                index++;
            }

            return index;
        }
    }
}
