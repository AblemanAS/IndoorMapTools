// Adapted from NetworkX 3.4.2, networkx/algorithms/matching.py
// https://github.com/networkx/networkx/tree/networkx-3.4.2
// Integer, complete-graph C# specialization of Edmonds/Galil weighted blossom.
// Copyright (C) 2004-2024, NetworkX Developers
// Aric Hagberg <hagberg@lanl.gov>, Dan Schult <dschult@colgate.edu>,
// Pieter Swart <swart@lanl.gov>. All rights reserved.
//
// Redistribution and use in source and binary forms, with or without
// modification, are permitted provided that the following conditions are met:
// * Redistributions of source code must retain the above copyright notice,
//   this list of conditions and the following disclaimer.
// * Redistributions in binary form must reproduce the above copyright notice,
//   this list of conditions and the following disclaimer in the documentation
//   and/or other materials provided with the distribution.
// * Neither the name of the NetworkX Developers nor the names of its
//   contributors may be used to endorse or promote products derived from this
//   software without specific prior written permission.
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
// AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
// IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE
// ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE
// LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR
// CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF
// SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS
// INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
// CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE)
// ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
// POSSIBILITY OF SUCH DAMAGE.

using System;
using System.Collections.Generic;

namespace IndoorMapTools.Algorithm.FGASolver
{
    // State is per call. No native binaries, floating point weights, or greedy fallback.
    internal sealed class MinimumWeightPerfectMatching
    {
        private sealed class Edge
        {
            internal readonly int V, W;
            internal Edge(int v, int w) { V = v; W = w; }
            internal Edge Reverse() => new Edge(W, V);
        }

        private sealed class Node
        {
            internal int Base, Label;
            internal Node Parent;
            internal Edge LabelEdge, BestEdge;
            internal long Dual;
            internal List<Node> Children;
            internal List<Edge> Edges, BestEdges;
            internal bool Removed;

            internal IEnumerable<int> Leaves()
            {
                var stack = new Stack<Node>();
                stack.Push(this);
                while(stack.Count != 0)
                {
                    var node = stack.Pop();
                    if(node.Children == null) yield return node.Base;
                    else foreach(var child in node.Children) stack.Push(child);
                }
            }
        }

        private readonly int count;
        private readonly long[,] weights;
        private readonly int[] mate;
        private readonly long[] dual;
        private readonly Node[] vertices, containing;
        private readonly List<Node> nodes = new List<Node>();
        private readonly bool[,] allowed;
        private readonly Stack<int> queue = new Stack<int>();

        internal static int[] Solve(uint[,] costs)
        {
            if(costs == null) throw new ArgumentNullException(nameof(costs));
            int n = costs.GetLength(0);
            if(costs.GetLength(1) != n || (n & 1) != 0)
                throw new ArgumentException("Matching requires an even, square cost matrix.", nameof(costs));
            for(int i = 0; i < n; i++)
                for(int j = i + 1; j < n; j++)
                    if(costs[i, j] != costs[j, i])
                        throw new ArgumentException("Matching costs must be symmetric.", nameof(costs));
            if(n == 0) return Array.Empty<int>();
            return new MinimumWeightPerfectMatching(costs).Run();
        }

        private MinimumWeightPerfectMatching(uint[,] costs)
        {
            count = costs.GetLength(0);
            weights = new long[count, count];
            mate = new int[count];
            dual = new long[count];
            vertices = new Node[count];
            containing = new Node[count];
            allowed = new bool[count, count];
            long maximum = 0, maxWeight = 0;
            for(int i = 0; i < count; i++)
                for(int j = i + 1; j < count; j++) maximum = Math.Max(maximum, costs[i, j]);
            for(int i = 0; i < count; i++)
                for(int j = i + 1; j < count; j++)
                {
                    long weight = maximum + 1 - costs[i, j];
                    weights[i, j] = weights[j, i] = weight;
                    maxWeight = Math.Max(maxWeight, weight);
                }
            for(int i = 0; i < count; i++)
            {
                mate[i] = -1;
                dual[i] = maxWeight;
                vertices[i] = containing[i] = new Node { Base = i };
                nodes.Add(vertices[i]);
            }
        }

        private long Slack(Edge e) => dual[e.V] + dual[e.W] - 2 * weights[e.V, e.W];
        private void Allow(Edge e) => allowed[e.V, e.W] = allowed[e.W, e.V] = true;
        private static T At<T>(List<T> list, int i) => list[(i % list.Count + list.Count) % list.Count];

        private void AssignLabel(int w, int label, int v)
        {
            var b = containing[w];
            vertices[w].Label = b.Label = label;
            vertices[w].LabelEdge = b.LabelEdge = v < 0 ? null : new Edge(v, w);
            vertices[w].BestEdge = b.BestEdge = null;
            if(label == 1) foreach(int leaf in b.Leaves()) queue.Push(leaf);
            else AssignLabel(mate[b.Base], 1, b.Base);
        }

        private int ScanBlossom(int v, int w)
        {
            var path = new List<Node>();
            int result = -1;
            while(v >= 0)
            {
                var b = containing[v];
                if((b.Label & 4) != 0) { result = b.Base; break; }
                path.Add(b);
                b.Label = 5;
                v = b.LabelEdge == null ? -1 : containing[b.LabelEdge.V].LabelEdge.V;
                if(w >= 0) { int temp = v; v = w; w = temp; }
            }
            foreach(var b in path) b.Label = 1;
            return result;
        }

        private IEnumerable<Edge> Incident(Node node)
        {
            foreach(int v in node.Leaves())
                for(int w = 0; w < count; w++)
                    if(v != w) yield return new Edge(v, w);
        }

        private void AddBlossom(int baseVertex, int v, int w)
        {
            var bb = containing[baseVertex];
            var bv = containing[v];
            var bw = containing[w];
            var b = new Node { Base = baseVertex, Children = new List<Node>(),
                Edges = new List<Edge> { new Edge(v, w) }, Label = 1, LabelEdge = bb.LabelEdge };
            nodes.Add(b);
            bb.Parent = b;
            while(bv != bb)
            {
                bv.Parent = b;
                b.Children.Add(bv);
                b.Edges.Add(bv.LabelEdge);
                v = bv.LabelEdge.V;
                bv = containing[v];
            }
            b.Children.Add(bb);
            b.Children.Reverse();
            b.Edges.Reverse();
            while(bw != bb)
            {
                bw.Parent = b;
                b.Children.Add(bw);
                b.Edges.Add(bw.LabelEdge.Reverse());
                w = bw.LabelEdge.V;
                bw = containing[w];
            }
            foreach(int leaf in b.Leaves())
            {
                if(containing[leaf].Label == 2) queue.Push(leaf);
                containing[leaf] = b;
            }
            var bestTo = new Dictionary<Node, Edge>();
            var neighbors = new List<Node>();
            foreach(var child in b.Children)
            {
                IEnumerable<Edge> edges = child.BestEdges ?? Incident(child);
                child.BestEdges = null;
                foreach(var edge in edges)
                {
                    var other = containing[edge.W] == b ? containing[edge.V] : containing[edge.W];
                    if(other == b || other.Label != 1) continue;
                    if(!bestTo.TryGetValue(other, out var best))
                    {
                        neighbors.Add(other);
                        bestTo.Add(other, edge);
                    }
                    else if(Slack(edge) < Slack(best)) bestTo[other] = edge;
                }
                child.BestEdge = null;
            }
            b.BestEdges = new List<Edge>();
            foreach(var other in neighbors)
            {
                var edge = bestTo[other];
                b.BestEdges.Add(edge);
                if(b.BestEdge == null || Slack(edge) < Slack(b.BestEdge)) b.BestEdge = edge;
            }
        }

        // Explicit iterator stacks preserve the upstream algorithm without CLR recursion depth limits.
        private static void Complete<T>(IEnumerator<T> initial, Func<T, IEnumerator<T>> next)
        {
            var stack = new Stack<IEnumerator<T>>();
            stack.Push(initial);
            try
            {
                while(stack.Count != 0)
                {
                    var top = stack.Peek();
                    if(top.MoveNext()) stack.Push(next(top.Current));
                    else { stack.Pop(); top.Dispose(); }
                }
            }
            finally { while(stack.Count != 0) stack.Pop().Dispose(); }
        }

        private void Expand(Node b, bool endStage) =>
            Complete(ExpandSteps(b, endStage).GetEnumerator(), child => ExpandSteps(child, endStage).GetEnumerator());

        private IEnumerable<Node> ExpandSteps(Node b, bool endStage)
        {
            foreach(var child in b.Children)
            {
                child.Parent = null;
                if(child.Children != null && endStage && child.Dual == 0) yield return child;
                else foreach(int v in child.Leaves()) containing[v] = child;
            }
            if(!endStage && b.Label == 2)
            {
                var entry = containing[b.LabelEdge.W];
                int j = b.Children.IndexOf(entry), step = -1;
                if((j & 1) != 0) { j -= b.Children.Count; step = 1; }
                int v = b.LabelEdge.V, w = b.LabelEdge.W;
                while(j != 0)
                {
                    var edge = step == 1 ? At(b.Edges, j) : At(b.Edges, j - 1).Reverse();
                    vertices[w].Label = vertices[edge.W].Label = 0;
                    AssignLabel(w, 2, v);
                    Allow(edge);
                    j += step;
                    edge = step == 1 ? At(b.Edges, j) : At(b.Edges, j - 1).Reverse();
                    v = edge.V; w = edge.W;
                    Allow(edge);
                    j += step;
                }
                var bw = At(b.Children, j);
                vertices[w].Label = bw.Label = 2;
                vertices[w].LabelEdge = bw.LabelEdge = new Edge(v, w);
                bw.BestEdge = null;
                j += step;
                while(At(b.Children, j) != entry)
                {
                    var bv = At(b.Children, j);
                    if(bv.Label != 1)
                    {
                        int reachable = -1;
                        foreach(int leaf in bv.Leaves())
                            if(vertices[leaf].Label != 0) { reachable = leaf; break; }
                        if(reachable >= 0)
                        {
                            vertices[reachable].Label = vertices[mate[bv.Base]].Label = 0;
                            AssignLabel(reachable, 2, vertices[reachable].LabelEdge.V);
                        }
                    }
                    j += step;
                }
            }
            b.Removed = true;
            nodes.Remove(b);
        }

        private void AugmentBlossom(Node b, int v) =>
            Complete(AugmentSteps(b, v).GetEnumerator(), item => AugmentSteps(item.Item1, item.Item2).GetEnumerator());

        private IEnumerable<Tuple<Node, int>> AugmentSteps(Node b, int v)
        {
            var t = vertices[v];
            while(t.Parent != b) t = t.Parent;
            if(t.Children != null) yield return Tuple.Create(t, v);
            int i = b.Children.IndexOf(t), j = i, step = -1;
            if((i & 1) != 0) { j -= b.Children.Count; step = 1; }
            while(j != 0)
            {
                j += step;
                t = At(b.Children, j);
                var edge = step == 1 ? At(b.Edges, j) : At(b.Edges, j - 1).Reverse();
                if(t.Children != null) yield return Tuple.Create(t, edge.V);
                j += step;
                t = At(b.Children, j);
                if(t.Children != null) yield return Tuple.Create(t, edge.W);
                mate[edge.V] = edge.W; mate[edge.W] = edge.V;
            }
            Rotate(b.Children, i);
            Rotate(b.Edges, i);
            b.Base = b.Children[0].Base;
        }

        private static void Rotate<T>(List<T> list, int start)
        {
            var prefix = list.GetRange(0, start);
            list.RemoveRange(0, start);
            list.AddRange(prefix);
        }

        private void Augment(int v, int w)
        {
            for(int side = 0; side < 2; side++)
            {
                int s = side == 0 ? v : w, j = side == 0 ? w : v;
                while(true)
                {
                    var bs = containing[s];
                    if(bs.Children != null) AugmentBlossom(bs, s);
                    mate[s] = j;
                    if(bs.LabelEdge == null) break;
                    var bt = containing[bs.LabelEdge.V];
                    s = bt.LabelEdge.V; j = bt.LabelEdge.W;
                    if(bt.Children != null) AugmentBlossom(bt, j);
                    mate[j] = s;
                }
            }
        }

        private int[] Run()
        {
            while(true)
            {
                foreach(var b in nodes)
                { b.Label = 0; b.LabelEdge = b.BestEdge = null; b.BestEdges = null; }
                Array.Clear(allowed, 0, allowed.Length);
                queue.Clear();
                for(int v = 0; v < count; v++)
                    if(mate[v] < 0 && containing[v].Label == 0) AssignLabel(v, 1, -1);
                bool augmented = false;
                while(true)
                {
                    while(queue.Count != 0 && !augmented)
                    {
                        int v = queue.Pop();
                        for(int w = 0; w < count; w++)
                        {
                            var bv = containing[v]; var bw = containing[w];
                            if(bv == bw) continue;
                            var edge = new Edge(v, w);
                            long slack = Slack(edge);
                            if(!allowed[v, w] && slack <= 0) Allow(edge);
                            if(allowed[v, w])
                            {
                                if(bw.Label == 0) AssignLabel(w, 2, v);
                                else if(bw.Label == 1)
                                {
                                    int baseVertex = ScanBlossom(v, w);
                                    if(baseVertex >= 0) AddBlossom(baseVertex, v, w);
                                    else { Augment(v, w); augmented = true; break; }
                                }
                                else if(vertices[w].Label == 0)
                                { vertices[w].Label = 2; vertices[w].LabelEdge = edge; }
                            }
                            else if(bw.Label == 1)
                            {
                                if(bv.BestEdge == null || slack < Slack(bv.BestEdge)) bv.BestEdge = edge;
                            }
                            else if(vertices[w].Label == 0)
                            {
                                if(vertices[w].BestEdge == null || slack < Slack(vertices[w].BestEdge))
                                    vertices[w].BestEdge = edge;
                            }
                        }
                    }
                    if(augmented) break;
                    int type = -1;
                    long delta = long.MaxValue;
                    Edge deltaEdge = null;
                    Node deltaBlossom = null;
                    for(int v = 0; v < count; v++)
                        if(containing[v].Label == 0 && vertices[v].BestEdge != null)
                        {
                            long d = Slack(vertices[v].BestEdge);
                            if(d < delta) { delta = d; type = 2; deltaEdge = vertices[v].BestEdge; }
                        }
                    foreach(var b in nodes)
                    {
                        if(b.Parent != null) continue;
                        if(b.Label == 1 && b.BestEdge != null)
                        {
                            long d = Slack(b.BestEdge) / 2;
                            if(d < delta) { delta = d; type = 3; deltaEdge = b.BestEdge; }
                        }
                    }
                    foreach(var b in nodes)
                        if(b.Children != null && b.Parent == null && b.Label == 2 && b.Dual < delta)
                        { delta = b.Dual; type = 4; deltaBlossom = b; }
                    if(type == -1) break;
                    for(int v = 0; v < count; v++)
                    {
                        if(containing[v].Label == 1) dual[v] -= delta;
                        else if(containing[v].Label == 2) dual[v] += delta;
                    }
                    foreach(var b in nodes)
                        if(b.Children != null && b.Parent == null)
                        {
                            if(b.Label == 1) b.Dual += delta;
                            else if(b.Label == 2) b.Dual -= delta;
                        }
                    if(type == 4) Expand(deltaBlossom, false);
                    else { Allow(deltaEdge); queue.Push(deltaEdge.V); }
                }
                if(!augmented) break;
                foreach(var b in nodes.ToArray())
                    if(!b.Removed && b.Children != null && b.Parent == null && b.Label == 1 && b.Dual == 0)
                        Expand(b, true);
            }
            for(int v = 0; v < count; v++)
                if(mate[v] < 0 || mate[v] == v || mate[mate[v]] != v)
                    throw new InvalidOperationException("A perfect matching could not be constructed.");
            return mate;
        }
    }
}
