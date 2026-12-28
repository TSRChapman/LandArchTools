using System;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace LandArchTools.Commands
{
    public class MultiOffsetCommand : Command
    {
        public MultiOffsetCommand()
        {
            Instance = this;
        }

        ///<summary>The only instance of this command.</summary>
        public static MultiOffsetCommand Instance { get; private set; }

        ///<returns>The command name as it appears on the Rhino command line.</returns>
        public override string EnglishName => "MultiOffset";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            try
            {
                // Get objects to offset
                var go = new GetObject();
                go.SetCommandPrompt("Select Closed Curves for Offset");
                go.GeometryFilter = ObjectType.Curve;
                go.SubObjectSelect = false;
                go.GetMultiple(1, 0);
                if (go.CommandResult() != Result.Success)
                    return go.CommandResult();

                // Get offset direction
                bool outward = false;
                var rc = RhinoGet.GetBool("Offset Direction", true, "Inward", "Outward", ref outward);
                if (rc != Result.Success)
                    return rc;

                // Get offset distance
                double distance = 0.0;
                rc = RhinoGet.GetNumber("Distance to Offset", true, ref distance);
                if (rc != Result.Success)
                    return rc;
                distance = Math.Abs(distance);
                if (distance <= doc.ModelAbsoluteTolerance)
                {
                    RhinoApp.WriteLine("Offset distance is too small");
                    return Result.Failure;
                }

                doc.Views.RedrawEnabled = false;

                int skipped = 0;
                int failed = 0;
                foreach (var obj in go.Objects())
                {
                    var curve = obj.Curve();
                    if (curve == null || !curve.IsClosed)
                    {
                        skipped++;
                        continue;
                    }

                    // Offset in the plane of the curve, or in plan if it is not planar
                    if (!curve.TryGetPlane(out Plane plane, doc.ModelAbsoluteTolerance))
                        plane = new Plane(curve.PointAtStart, Vector3d.ZAxis);

                    // A positive offset is outward on a counter clockwise curve
                    var orientation = curve.ClosedCurveOrientation(plane);
                    if (orientation == CurveOrientation.Undefined)
                    {
                        failed++;
                        continue;
                    }
                    bool positive = outward == (orientation == CurveOrientation.CounterClockwise);

                    var offsetCurves = curve.Offset(
                        plane,
                        positive ? distance : -distance,
                        doc.ModelAbsoluteTolerance,
                        CurveOffsetCornerStyle.Sharp
                    );
                    if (offsetCurves == null || offsetCurves.Length == 0)
                    {
                        failed++;
                        continue;
                    }

                    // An offset can split into several curves
                    foreach (var offsetCurve in offsetCurves)
                        doc.Objects.AddCurve(offsetCurve);
                }

                if (skipped > 0)
                    RhinoApp.WriteLine($"Skipped {skipped} open curves");
                if (failed > 0)
                    RhinoApp.WriteLine($"{failed} curves could not be offset by this distance");

                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
                return Result.Success;
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine($"Failed to execute: {ex.Message}");
                doc.Views.RedrawEnabled = true;
                return Result.Failure;
            }
        }
    }
}