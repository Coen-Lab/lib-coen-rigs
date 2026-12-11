using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using Bonsai;
using Bonsai.Dag;
using Bonsai.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using CoenRigs.Control;

namespace CoenRigs.Devices.Tests
{
    [TestClass]
    public class StageCommandsTests
    {
        static string Resource(string name)
        {
            using (var stream = typeof(LickSpoutStage).Assembly.GetManifestResourceStream("CoenRigs.Devices." + name))
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }

        [TestMethod]
        public void EachOnCommandBecomesTheCommandOfItsName()
        {
            var text = Resource("LickSpoutStage.bonsai");
            var heard = Regex.Matches(text, @"""orcl:OnCommand"">\s*<orcl:Name>(\w+)</orcl:Name>").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
            var sent = Regex.Matches(text, @"<dev:Command>(\w+)</dev:Command>").Cast<Match>().Select(m => m.Groups[1].Value).ToArray();
            Assert.AreEqual(15, heard.Length);
            CollectionAssert.AreEqual(heard, sent.Take(heard.Length).ToArray(), "each OnCommand feeds the command of its own name");
            foreach (var name in heard) Assert.IsTrue(Enum.IsDefined(typeof(LickSpoutCommand), name), name);
        }

        // A piece declares exactly the commands and parameters it takes (DeclareControls, read as Bonsai reads it),
        // so no workflow declares them for it.
        [DataTestMethod]
        [DataRow("LickSpoutStage.bonsai", "LickSpoutStage")]
        [DataRow("ManualPulses.bonsai", "ManualPulses")]
        public void ThePieceDeclaresWhatItTakes(string file, string piece)
        {
            var text = Resource(file);
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(text))) builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            var declared = builder.Workflow.Select(n => ExpressionBuilder.GetWorkflowElement(n.Value)).OfType<DeclareControls>().Single();
            Assert.AreEqual(piece, declared.Piece);
            Func<string, string[]> names = type => Regex.Matches(text, @"""orcl:" + type + @""">\s*<orcl:Name>(\w+)</orcl:Name>").Cast<Match>().Select(m => m.Groups[1].Value).Distinct().OrderBy(n => n).ToArray();
            CollectionAssert.AreEqual(names("OnCommand"), declared.Commands.Select(c => c.Name).OrderBy(n => n).ToArray());
            CollectionAssert.AreEqual(names("OnParameterSet").Union(names("ParameterDefault")).OrderBy(n => n).ToArray(), declared.Parameters.Select(p => p.Name).OrderBy(n => n).ToArray());
            Assert.IsTrue(declared.Commands.All(c => !string.IsNullOrEmpty(c.Description)) && declared.Parameters.All(p => !string.IsNullOrEmpty(p.Description)), "every declaration says what it does");
        }

        // The stage draws the spouts out at the controller's stop (OnStopping), given 2 s before the workflow ends: five
        // times the computed retract (1500 steps at 280 us on separate motors in parallel, about 0.4 s). The stop reaches the
        // stage's third input behind Homed, through a gate that is its own branch (an AsyncSubject the stage subscribes to),
        // never an input of the stage like the commands' gate: Bonsai subscribes a node's inputs only as it subscribes the
        // node, and the stage merges commands before the stop, so a gate on its input would take Homed after the commands'.
        [TestMethod]
        public void TheStageAsksForTwoSecondsAtTheStop()
        {
            var text = Resource("LickSpoutStage.bonsai");
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(text))) builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            var graph = builder.Workflow;
            Func<Node<ExpressionBuilder, ExpressionBuilderArgument>, object> element = n => ExpressionBuilder.GetWorkflowElement(n.Value);
            Func<Node<ExpressionBuilder, ExpressionBuilderArgument>, string, Node<ExpressionBuilder, ExpressionBuilderArgument>> input = (node, label) =>
                graph.Single(n => n.Successors.Any(e => e.Target == node && e.Label.Name == label));
            Func<object, string> subscribed = e => e is SubscribeSubject ? ((SubscribeSubject)e).Name : null;
            Func<string, Node<ExpressionBuilder, ExpressionBuilderArgument>> publisher = name =>
                graph.Single(n => n.Value is SubjectExpressionBuilder && ((SubjectExpressionBuilder)n.Value).Name == name);

            var declared = graph.Select(element).OfType<DeclareControls>().Single();
            Assert.AreEqual(2, declared.StopDelaySeconds);
            var stage = graph.Single(n => element(n) is LickSpoutStage);

            var commandsGate = input(stage, "Source1");
            Assert.IsInstanceOfType(element(commandsGate), typeof(Bonsai.Reactive.SubscribeWhen), "the commands are gated on Homed");
            Assert.AreEqual("LickSpoutStage.Homed", subscribed(element(input(commandsGate, "Source2"))));

            var stop = subscribed(element(input(stage, "Source3")));
            Assert.IsNotNull(stop, "the stage's third input is a subject, not a gate of its own");
            var kept = publisher(stop);
            Assert.IsInstanceOfType(kept.Value, typeof(Bonsai.Reactive.AsyncSubject));
            Assert.AreEqual(0, kept.Successors.Count, "the stop's gate is its own branch, subscribed before the stage");
            var stopGate = input(kept, "Source1");
            Assert.IsInstanceOfType(element(stopGate), typeof(Bonsai.Reactive.SubscribeWhen), "the stop is gated on Homed");
            Assert.AreEqual("LickSpoutStage.Homed", subscribed(element(input(stopGate, "Source2"))));
            var stopping = publisher(subscribed(element(input(stopGate, "Source1"))));
            Assert.IsInstanceOfType(element(input(input(stopping, "Source1"), "Source1")), typeof(OnStopping), "the stop is the controller's Stopping event, taken once");
            Assert.IsFalse(stopGate.Successors.Any(e => e.Target == stage), "the stop's gate is not an input of the stage");
        }

        // Each driver's MoveLickSpoutDriver feeds its commands to the driver and its events (SpoutMotorsLeftPowered,
        // SpoutMoveNotStopped) to the experiment's Events.
        [TestMethod]
        public void EachDriversMoverFeedsItsCommandsAndTheEvents()
        {
            WorkflowBuilder builder;
            using (var reader = XmlReader.Create(new StringReader(Resource("LickSpoutStage.bonsai")))) builder = (WorkflowBuilder)WorkflowBuilder.Serializer.Deserialize(reader);
            var movers = builder.Workflow.Where(n => ExpressionBuilder.GetWorkflowElement(n.Value) is MoveLickSpoutDriver).ToList();
            Assert.AreEqual(2, movers.Count);
            foreach (var mover in movers)
            {
                var reached = new System.Collections.Generic.HashSet<string>();
                var next = new System.Collections.Generic.Queue<Node<ExpressionBuilder, ExpressionBuilderArgument>>(new[] { mover });
                while (next.Count > 0)
                {
                    var node = next.Dequeue();
                    if (node.Value is MulticastSubject) reached.Add(((MulticastSubject)node.Value).Name);
                    foreach (var edge in node.Successors) next.Enqueue(edge.Target);
                }
                var driver = ((MoveLickSpoutDriver)ExpressionBuilder.GetWorkflowElement(mover.Value)).Driver;
                CollectionAssert.AreEquivalent(new[] { "StepperDriver-" + driver + ".Commands", "Events" }, reached.ToArray());
            }
        }
    }
}
