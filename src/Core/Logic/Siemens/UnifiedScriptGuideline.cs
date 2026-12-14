using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Esprima;
using Esprima.Ast;

namespace TiaMcp.Logic.Siemens
{
    /// <summary>Offline guideline hints for WinCC Unified script files; syntactic only, a script is never run.</summary>
    internal static class UnifiedScriptGuideline
    {
        internal const string LegacyApi = "guide-unified-legacy-api", TagInLoop = "guide-unified-tag-in-loop", Blocking = "guide-unified-blocking";
        private const int MaxNesting = 256, MaxParsedLength = 262144, ParserStack = 256 * 1024 * 1024;
        private static readonly HashSet<string> IterationMethods = new HashSet<string>(StringComparer.Ordinal)
            { "forEach", "map", "filter", "reduce", "reduceRight", "some", "every", "find", "findIndex", "flatMap" };

        internal sealed class Hit
        {
            internal string Rule = "";
            internal int Line;
            internal int Column;
            internal string Severity = "warning";
            internal string? Symbol;
            internal string Message = "";
        }

        private sealed class LoopContext
        {
            internal string Kind = "";
            internal int Line;
            internal int Count;
            internal Node? First;
            internal string? Symbol;
        }

        // Legacy hints always run. Loop and blocking rules need a parsed script; notParsed then says why they did not run (null = parsed).
        internal static List<Hit> Analyze(string text, out string? notParsed)
        {
            var hits = new List<Hit>();
            string masked = UnifiedScriptHints.Mask(text, out var closing);
            foreach (var hint in UnifiedScriptHints.Hints(text, masked, closing))
            {
                string rule = (string)hint["rule"]!;
                string? equivalent = (string?)hint["unifiedEquivalent"];
                hits.Add(new Hit { Rule = LegacyApi, Line = (int)hint["line"]!, Column = (int)hint["column"]!, Symbol = (string?)hint["match"],
                    Severity = rule == "UJS007" ? "info" : "warning",
                    Message = rule + ": " + (string)hint["message"]! + (equivalent == null ? "" : " Suggested: " + equivalent + ".") });
            }
            var tree = Parse(text, masked, out notParsed);
            if (tree == null) return hits;
            hits.AddRange(Ordered(TagLoops(tree)));
            hits.AddRange(Ordered(BlockingLoops(tree)));
            return hits;
        }

        private static IEnumerable<Hit> Ordered(IEnumerable<Hit> hits) => hits.OrderBy(h => h.Line).ThenBy(h => h.Column);

        private static Node? Parse(string text, string masked, out string? notParsed)
        {
            notParsed = null;
            if (text.Length > MaxParsedLength)
            {
                notParsed = "Script has more than 262,144 characters and was not parsed; loop and blocking rules need a parsed script.";
                return null;
            }
            // The mask does not know regex literals (/[/*]/ reads as a comment), so the raw text is counted as well; a script can still hide
            // nesting from both counts by closing each level in a string literal behind such a regex, and the dedicated parser stack covers that.
            if (Math.Max(Deepest(masked), Deepest(text)) > MaxNesting)
            {
                notParsed = "Bracket nesting is deeper than 256; the script was not parsed.";
                return null;
            }
            var parser = new JavaScriptParser(new ParserOptions {
                Tolerant = false, AllowReturnOutsideFunction = true, RegExpParseMode = RegExpParseMode.Skip });
            Node? tree = null;
            Exception? error = null;
            // The parser recurses per nesting level; a large dedicated stack keeps deep scripts from ending the server process.
            var thread = new Thread(() =>
            {
                // A script the parser rejects must only skip the loop and blocking rules; the error becomes the notRun reason.
                try { tree = parser.ParseModule(text); }
                catch (Exception ex) { error = ex; }
            }, ParserStack) { IsBackground = true };
            thread.Start();
            thread.Join();
            if (error != null || tree == null)
            {
                string message = error?.Message ?? "no syntax tree";
                if (message.Length > 200) message = message.Substring(0, 200);
                notParsed = "JavaScript parse failed (" + message + "); loop and blocking rules need a parsed script.";
                return null;
            }
            return tree;
        }

        private static int Deepest(string text)
        {
            int depth = 0, deepest = 0;
            foreach (char c in text)
            {
                if (c is '(' or '[' or '{') deepest = Math.Max(deepest, ++depth);
                else if (c is ')' or ']' or '}' && depth > 0) depth--;
            }
            return deepest;
        }

        private static List<Hit> TagLoops(Node tree)
        {
            var contexts = new List<LoopContext>();
            var stack = new Stack<(Node Node, LoopContext? Context, LoopContext? Callback)>();
            stack.Push((tree, null, null));
            while (stack.Count > 0)
            {
                var (node, context, callback) = stack.Pop();
                Node? access = TagAccess(node);
                if (access != null && context != null)
                {
                    context.Count++;
                    if (context.First == null || Before(access, context.First))
                    {
                        context.First = access;
                        context.Symbol = Symbol(access);
                    }
                }
                var children = node.ChildNodes.ToList();
                if (LoopKind(node) is { } kind)
                {
                    var body = LoopBody(node);
                    var test = LoopTest(node);
                    var update = (node as ForStatement)?.Update;
                    LoopContext? inner = context;
                    if (inner == null) contexts.Add(inner = new LoopContext { Kind = kind, Line = node.Location.Start.Line });
                    for (int i = children.Count - 1; i >= 0; i--)
                    {
                        var child = children[i];
                        bool repeated = ReferenceEquals(child, body) || ReferenceEquals(child, test) || ReferenceEquals(child, update);
                        stack.Push((child, repeated ? inner : context, null));
                    }
                    continue;
                }
                if (node is IFunction function)
                {
                    // A function defined in a loop does not run per iteration by itself; an iteration callback does.
                    for (int i = children.Count - 1; i >= 0; i--)
                        stack.Push((children[i], callback != null && ReferenceEquals(children[i], function.Body) ? callback : null, null));
                    continue;
                }
                LoopContext? callbackContext = null;
                if (IterationCall(node) is { } method)
                {
                    callbackContext = context;
                    if (callbackContext == null && ((CallExpression)node).Arguments.Any(a => a is ArrowFunctionExpression or FunctionExpression))
                        contexts.Add(callbackContext = new LoopContext { Kind = "." + method + "() callback", Line = node.Location.Start.Line });
                }
                for (int i = children.Count - 1; i >= 0; i--)
                {
                    var child = children[i];
                    bool isCallback = callbackContext != null && child is ArrowFunctionExpression or FunctionExpression
                        && ((CallExpression)node).Arguments.Contains(child);
                    stack.Push((child, context, isCallback ? callbackContext : null));
                }
            }
            return contexts.Where(c => c.Count > 0).Select(c => new Hit {
                Rule = TagInLoop, Line = c.First!.Location.Start.Line, Column = c.First.Location.Start.Column, Symbol = c.Symbol,
                Message = "Tags() is called once per iteration of the " + c.Kind + " on line " + c.Line + " (" + c.Count
                    + (c.Count == 1 ? " call" : " calls") + " in the loop). Read or write these tags together as one tag set outside the loop."
            }).ToList();
        }

        private static List<Hit> BlockingLoops(Node tree)
        {
            var hits = new List<Hit>();
            var stack = new Stack<Node>();
            stack.Push(tree);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                foreach (var child in node.ChildNodes) stack.Push(child);
                if (LoopKind(node) is not { } kind || Awaits(node)) continue;
                var test = LoopTest(node);
                int line = node.Location.Start.Line;
                var hit = new Hit { Rule = Blocking, Line = line, Column = node.Location.Start.Column };
                if ((node is ForStatement && test == null || test is Literal { BooleanValue: true } or Literal { NumericValue: 1d }) && !HasExit(node))
                    hit.Message = "The " + kind + " on line " + line + " has no exit and never awaits, so it keeps the script busy. Run the work "
                        + "from a timer or a tag change event instead.";
                // A polling loop that calls work in its body is a work loop, not a busy wait.
                else if (test == null || Walk(LoopBody(node)!).Any(n => n is CallExpression)) continue;
                else if (First(test, ClockSymbol) is { } clock)
                {
                    hit.Symbol = clock.Symbol;
                    hit.Message = "The " + kind + " on line " + line + " waits by polling the clock (" + clock.Symbol + "), which keeps the script "
                        + "busy. Avoid busy-wait loops; schedule the follow-up step instead.";
                }
                else if (First(test, TagRead) is { } poll)
                {
                    hit.Symbol = poll.Symbol;
                    hit.Message = "The " + kind + " on line " + line + " polls a tag with Tags().Read() in its condition, which keeps the script "
                        + "busy. React to the tag change in an event or check it from a timer.";
                }
                else continue;
                hits.Add(hit);
            }
            return hits;
        }

        private static string? LoopKind(Node node) => node switch {
            ForStatement => "for loop",
            ForInStatement => "for...in loop",
            ForOfStatement => "for...of loop",
            WhileStatement => "while loop",
            DoWhileStatement => "do...while loop",
            _ => null
        };

        private static Node? LoopBody(Node node) => node switch {
            ForStatement f => f.Body,
            ForInStatement f => f.Body,
            ForOfStatement f => f.Body,
            WhileStatement w => w.Body,
            DoWhileStatement d => d.Body,
            _ => null
        };

        private static Node? LoopTest(Node node) => node switch {
            ForStatement f => f.Test,
            WhileStatement w => w.Test,
            DoWhileStatement d => d.Test,
            _ => null
        };

        private static string? IterationCall(Node node) =>
            node is CallExpression { Callee: StaticMemberExpression { Computed: false, Property: Identifier name } }
                && IterationMethods.Contains(name.Name) ? name.Name : null;

        // Tags(...) or HMIRuntime.Tags(...); other members of Tags/HMIRuntime are not tag calls.
        private static bool TagCall(Node? node) => node is CallExpression call && (call.Callee is Identifier { Name: "Tags" }
            || call.Callee is StaticMemberExpression { Computed: false, Object: Identifier { Name: "HMIRuntime" }, Property: Identifier { Name: "Tags" } });

        // The inner tag call of Tags(...).Read()/.Write(...) or of a declarator that keeps the tag object; null otherwise.
        private static Node? TagAccess(Node node, bool readOnly = false)
        {
            if (node is CallExpression { Callee: StaticMemberExpression { Computed: false, Property: Identifier property } member }
                    && (property.Name == "Read" || !readOnly && property.Name == "Write") && TagCall(member.Object))
                return member.Object;
            return !readOnly && node is VariableDeclarator declarator && TagCall(declarator.Init) ? declarator.Init : null;
        }

        private static string? Symbol(Node tagCall) =>
            ((CallExpression)tagCall).Arguments.FirstOrDefault() is Literal literal ? literal.StringValue : null;

        private static bool Before(Node a, Node b) => a.Location.Start.Line < b.Location.Start.Line
            || a.Location.Start.Line == b.Location.Start.Line && a.Location.Start.Column < b.Location.Start.Column;

        private static (Node Node, string? Symbol)? ClockSymbol(Node node)
        {
            if (node is CallExpression { Callee: StaticMemberExpression { Computed: false, Object: Identifier owner, Property: Identifier { Name: "now" } } }
                    && owner.Name is "Date" or "performance")
                return (node, owner.Name + ".now()");
            if (node is NewExpression { Callee: Identifier { Name: "Date" } }) return (node, "new Date()");
            return null;
        }

        private static (Node Node, string? Symbol)? TagRead(Node node) =>
            TagAccess(node, readOnly: true) is { } call ? (call, Symbol(call)) : null;

        // The first match in source order inside an expression, not entering functions.
        private static (Node Node, string? Symbol)? First(Node root, Func<Node, (Node Node, string? Symbol)?> match)
        {
            (Node Node, string? Symbol)? best = null;
            foreach (var node in Walk(root))
                if (match(node) is { } found && (best == null || Before(found.Node, best.Value.Node))) best = found;
            return best;
        }

        // Root and the descendants that run as part of it: nested functions are not entered.
        private static IEnumerable<Node> Walk(Node root)
        {
            var stack = new Stack<Node>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (node is IFunction) continue;
                yield return node;
                foreach (var child in node.ChildNodes) stack.Push(child);
            }
        }

        private static bool Awaits(Node loop)
        {
            if (loop is ForOfStatement { Await: true }) return true;
            var parts = loop switch {
                ForStatement f => new Node?[] { f.Init, f.Test, f.Update, f.Body },
                ForInStatement f => new Node?[] { f.Right, f.Body },
                ForOfStatement f => new Node?[] { f.Right, f.Body },
                _ => new[] { LoopTest(loop), LoopBody(loop) }
            };
            foreach (var part in parts)
                if (part != null && Walk(part).Any(n => n is AwaitExpression or YieldExpression)) return true;
            return false;
        }

        private static bool HasExit(Node loop)
        {
            var body = LoopBody(loop);
            if (body == null) return false;
            var stack = new Stack<(Node Node, bool Nested)>();
            stack.Push((body, false));
            while (stack.Count > 0)
            {
                var (node, nested) = stack.Pop();
                if (node is IFunction) continue;
                if (node is ReturnStatement or ThrowStatement) return true;
                if (node is BreakStatement brk && (brk.Label != null || !nested)) return true;
                bool inner = nested || LoopKind(node) != null || node is SwitchStatement;
                foreach (var child in node.ChildNodes) stack.Push((child, inner));
            }
            return false;
        }
    }
}
