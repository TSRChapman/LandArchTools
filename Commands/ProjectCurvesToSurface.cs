using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Geometry.Intersect;
using Rhino.Input;

namespace LandArchTools.Commands
{
    public class ProjectCurvesToSurface : Command
    {
        public ProjectCurvesToSurface()
        {
            Instance = this;
        }

        ///<summary>The only instance of this command.</summary>
        public static ProjectCurvesToSurface Instance { get; private set; }

        ///<returns>The command name as it appears on the Rhino command line.</returns>
        public override string EnglishName => "ProjectCurvesToSurface";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            try
            {
                // Get curves to project
                ObjRef[] curveRefs;
                var rc = RhinoGet.GetMultipleObjects(
                    "Select curves to project",
                    false,
                    ObjectType.Curve,
                    out curveRefs
                );
                if (rc != Result.Success || !curveRefs.Any())
                    return rc;

                // Get target surface/mesh
                ObjRef targetRef;
                rc = RhinoGet.GetOneObject(
                    "Select the TIN to project onto",
                    false,
                    ObjectType.Surface | ObjectType.Brep | ObjectType.Mesh,
                    out targetRef
                );
                if (rc != Result.Success)
                    return rc;

                // Disable redraw for performance
                doc.Views.RedrawEnabled = false;

                // Convert mesh to NURBS if necessary
                var isMesh = targetRef.Geometry().ObjectType == ObjectType.Mesh;
                Brep targetBrep = null;

                if (isMesh)
                {
                    var mesh = targetRef.Mesh();
                    if (mesh != null)
                    {
                        targetBrep = Brep.CreateFromMesh(mesh, false);
                    }
                }
                else
                {
                    targetBrep = targetRef.Brep();
                }

                if (targetBrep == null)
                {
                    RhinoApp.WriteLine("Failed to convert target to valid geometry");
                    return Result.Failure;
                }

                // Process each curve
                int missed = 0;
                foreach (var curveRef in curveRefs)
                {
                    var curve = (curveRef.Curve()).ToNurbsCurve();
                    
                    if (curve == null) continue;

                    // Get control points
                    var points = curve.Points;
                    var newPoints = new List<ControlPoint>();

                    // Project each point
                    foreach (var point in points)
                    {
                        var pt = point.Location;
                        if (!TryProjectPoint(pt, targetBrep, out Point3d projectedPt))
                            missed++;

                        // Create new control point with projected location
                        newPoints.Add(new ControlPoint(projectedPt, point.Weight));
                    }

                    // Create new curve with projected points
                    var newCurve = curve.Duplicate() as Curve;
                    if (newCurve is NurbsCurve nurbsCurve)
                    {
                        for (int i = 0; i < newPoints.Count; i++)
                        {
                            nurbsCurve.Points[i] = newPoints[i];
                        }
                    }

                    // Add the new curve to the document
                    doc.Objects.AddCurve(newCurve);
                }

                if (missed > 0)
                    RhinoApp.WriteLine($"Warning: {missed} control points are not above or below the target and were left at their original level");

                // Clean up if we created a temporary brep
                if (isMesh)
                {
                    targetBrep.Dispose();
                }

                return Result.Success;
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine($"Failed to project curves: {ex.Message}");
                return Result.Failure;
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }
        }

        private static bool TryProjectPoint(Point3d point, Brep target, out Point3d projected)
        {
            // Try shooting rays in both directions
            var upRay = new Ray3d(point, Vector3d.ZAxis);
            var downRay = new Ray3d(point, -Vector3d.ZAxis);

            var upIntersections = Intersection.RayShoot(upRay, new[] { target }, 1);
            var downIntersections = Intersection.RayShoot(downRay, new[] { target }, 1);

            // Check up direction first
            if (upIntersections != null && upIntersections.Any())
            {
                projected = upIntersections.First();
                return true;
            }

            // Then check down direction
            if (downIntersections != null && downIntersections.Any())
            {
                projected = downIntersections.First();
                return true;
            }

            // Keep the original point, moving it sideways to the target would change the plan shape
            projected = point;
            return false;
        }
    }
}