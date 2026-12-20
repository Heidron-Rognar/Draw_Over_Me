using System;
using System.Collections.Generic;

namespace FlowTrace.Core.Tags
{
    /// <summary>
    /// Exact global 1-to-1 min-cost bipartite assignment (1-based Kuhn-Munkres / Hungarian algorithm)
    /// solved per connected conflict cluster. Stops crowded parallel-duct corridors from having one
    /// shifted tag steal the neighboring duct's run and leave both mismatched.
    /// </summary>
    public static class GlobalAssignment
    {
        private const int MaxClusterDimension = 64;

        public sealed class Edge
        {
            public int TagIndex;
            public int SegmentIndex;
            public double Cost;

            public Edge()
            {
            }

            public Edge(int tagIndex, int segmentIndex, double cost)
            {
                TagIndex = tagIndex;
                SegmentIndex = segmentIndex;
                Cost = cost;
            }
        }

        /// <summary>
        /// Solves global minimum-cost 1-to-1 matching over candidate-to-segment edges.
        /// Edges with Cost &gt;= unmatchedCost are never selected. Clusters larger than 64x64 fall
        /// back cleanly to greedy ascending-cost matching so pathological drawings stay instant.
        /// Returns a dictionary mapping TagIndex -&gt; SegmentIndex.
        /// </summary>
        public static Dictionary<int, int> Solve(IList<Edge> edges, double unmatchedCost)
        {
            Dictionary<int, int> assignments = new Dictionary<int, int>();
            if (edges == null || edges.Count == 0)
            {
                return assignments;
            }

            // Group edges into connected bipartite components so most solves are tiny (2x2 .. 12x12).
            Dictionary<int, List<int>> byTag = new Dictionary<int, List<int>>();
            Dictionary<int, List<int>> bySeg = new Dictionary<int, List<int>>();
            for (int e = 0; e < edges.Count; e++)
            {
                Edge edge = edges[e];
                if (edge == null || edge.Cost >= unmatchedCost)
                {
                    continue;
                }
                AddEdgeIndex(byTag, edge.TagIndex, e);
                AddEdgeIndex(bySeg, edge.SegmentIndex, e);
            }

            HashSet<int> visitedTags = new HashSet<int>();
            HashSet<int> visitedSegs = new HashSet<int>();

            foreach (int seedTag in byTag.Keys)
            {
                if (visitedTags.Contains(seedTag))
                {
                    continue;
                }

                List<int> clusterTags = new List<int>();
                List<int> clusterSegs = new List<int>();
                List<int> clusterEdges = new List<int>();
                HashSet<int> seenEdges = new HashSet<int>();

                Queue<int> queue = new Queue<int>();
                visitedTags.Add(seedTag);
                queue.Enqueue(seedTag); // positive encoded as tag+1, negative as -(seg+1)

                while (queue.Count > 0)
                {
                    int token = queue.Dequeue();
                    if (token > 0)
                    {
                        int tag = token - 1;
                        clusterTags.Add(tag);
                        List<int> inc;
                        if (byTag.TryGetValue(tag, out inc))
                        {
                            foreach (int eIdx in inc)
                            {
                                if (seenEdges.Add(eIdx))
                                {
                                    clusterEdges.Add(eIdx);
                                }
                                int seg = edges[eIdx].SegmentIndex;
                                if (visitedSegs.Add(seg))
                                {
                                    queue.Enqueue(-(seg + 1));
                                }
                            }
                        }
                    }
                    else
                    {
                        int seg = (-token) - 1;
                        clusterSegs.Add(seg);
                        List<int> inc;
                        if (bySeg.TryGetValue(seg, out inc))
                        {
                            foreach (int eIdx in inc)
                            {
                                if (seenEdges.Add(eIdx))
                                {
                                    clusterEdges.Add(eIdx);
                                }
                                int tag = edges[eIdx].TagIndex;
                                if (visitedTags.Add(tag))
                                {
                                    queue.Enqueue(tag + 1);
                                }
                            }
                        }
                    }
                }

                if (clusterTags.Count == 0 || clusterSegs.Count == 0)
                {
                    continue;
                }

                // Trivial 1-tag cluster: take its cheapest edge immediately.
                if (clusterTags.Count == 1)
                {
                    double bestCost = unmatchedCost;
                    int bestSeg = -1;
                    foreach (int eIdx in clusterEdges)
                    {
                        Edge edge = edges[eIdx];
                        if (edge.Cost < bestCost)
                        {
                            bestCost = edge.Cost;
                            bestSeg = edge.SegmentIndex;
                        }
                    }
                    if (bestSeg >= 0)
                    {
                        assignments[clusterTags[0]] = bestSeg;
                    }
                    continue;
                }

                if (clusterTags.Count > MaxClusterDimension || clusterSegs.Count > MaxClusterDimension)
                {
                    SolveGreedy(edges, clusterEdges, unmatchedCost, assignments);
                    continue;
                }

                SolveHungarian(edges, clusterTags, clusterSegs, clusterEdges, unmatchedCost, assignments);
            }

            return assignments;
        }

        private static void SolveHungarian(
            IList<Edge> edges,
            List<int> tags,
            List<int> segs,
            List<int> clusterEdgeIndices,
            double unmatchedCost,
            Dictionary<int, int> output)
        {
            int m = tags.Count;
            int n = segs.Count;
            int cols = n + m; // Pad with m dummy "unmatched" columns of cost unmatchedCost.

            Dictionary<int, int> tagToRow = new Dictionary<int, int>(m);
            for (int i = 0; i < m; i++) tagToRow[tags[i]] = i;

            Dictionary<int, int> segToCol = new Dictionary<int, int>(n);
            for (int j = 0; j < n; j++) segToCol[segs[j]] = j;

            // Default: unreachable real pairs cost more than leaving the tag unmatched.
            double forbiddenCost = unmatchedCost + 1000000.0;
            double[,] cost = new double[m, cols];
            for (int i = 0; i < m; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    cost[i, j] = forbiddenCost;
                }
                for (int j = n; j < cols; j++)
                {
                    cost[i, j] = unmatchedCost;
                }
            }

            foreach (int eIdx in clusterEdgeIndices)
            {
                Edge edge = edges[eIdx];
                int r = tagToRow[edge.TagIndex];
                int c = segToCol[edge.SegmentIndex];
                if (edge.Cost < cost[r, c])
                {
                    cost[r, c] = edge.Cost;
                }
            }

            // 1-based potentials and matching array (cols >= m guarantees a full row matching).
            double[] u = new double[m + 1];
            double[] v = new double[cols + 1];
            int[] p = new int[cols + 1];
            int[] way = new int[cols + 1];

            for (int i = 1; i <= m; i++)
            {
                p[0] = i;
                int j0 = 0;
                double[] minv = new double[cols + 1];
                bool[] used = new bool[cols + 1];
                for (int j = 0; j <= cols; j++)
                {
                    minv[j] = double.PositiveInfinity;
                }

                do
                {
                    used[j0] = true;
                    int i0 = p[j0];
                    double delta = double.PositiveInfinity;
                    int j1 = 0;
                    for (int j = 1; j <= cols; j++)
                    {
                        if (used[j])
                        {
                            continue;
                        }
                        double cur = cost[i0 - 1, j - 1] - u[i0] - v[j];
                        if (cur < minv[j])
                        {
                            minv[j] = cur;
                            way[j] = j0;
                        }
                        if (minv[j] < delta)
                        {
                            delta = minv[j];
                            j1 = j;
                        }
                    }
                    for (int j = 0; j <= cols; j++)
                    {
                        if (used[j])
                        {
                            u[p[j]] += delta;
                            v[j] -= delta;
                        }
                        else
                        {
                            minv[j] -= delta;
                        }
                    }
                    j0 = j1;
                } while (p[j0] != 0);

                do
                {
                    int j1 = way[j0];
                    p[j0] = p[j1];
                    j0 = j1;
                } while (j0 != 0);
            }

            for (int j = 1; j <= n; j++)
            {
                int row = p[j];
                if (row >= 1 && row <= m && cost[row - 1, j - 1] < unmatchedCost)
                {
                    output[tags[row - 1]] = segs[j - 1];
                }
            }
        }

        private static void SolveGreedy(
            IList<Edge> edges,
            List<int> clusterEdgeIndices,
            double unmatchedCost,
            Dictionary<int, int> output)
        {
            List<Edge> sorted = new List<Edge>(clusterEdgeIndices.Count);
            foreach (int eIdx in clusterEdgeIndices)
            {
                if (edges[eIdx].Cost < unmatchedCost)
                {
                    sorted.Add(edges[eIdx]);
                }
            }
            sorted.Sort(delegate(Edge a, Edge b) { return a.Cost.CompareTo(b.Cost); });

            HashSet<int> usedTags = new HashSet<int>();
            HashSet<int> usedSegs = new HashSet<int>();
            foreach (Edge edge in sorted)
            {
                if (usedTags.Contains(edge.TagIndex) || usedSegs.Contains(edge.SegmentIndex))
                {
                    continue;
                }
                usedTags.Add(edge.TagIndex);
                usedSegs.Add(edge.SegmentIndex);
                output[edge.TagIndex] = edge.SegmentIndex;
            }
        }

        private static void AddEdgeIndex(Dictionary<int, List<int>> map, int key, int edgeIdx)
        {
            List<int> list;
            if (!map.TryGetValue(key, out list))
            {
                list = new List<int>();
                map[key] = list;
            }
            list.Add(edgeIdx);
        }
    }
}
