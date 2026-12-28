using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;

namespace LandArchTools.Commands
{
    public class ScatterBlocksCommand : Command
    {
        public ScatterBlocksCommand()
        {
            Instance = this;
        }

        ///<summary>The only instance of the MyCommand command.</summary>
        public static ScatterBlocksCommand Instance { get; private set; }

        public override string EnglishName => "ScatterBlocks";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            try
            {
                // Get user options
                Result rs = getUserOptions(
                    out ObjRef surface,
                    out ObjRef[] blocks,
                    out int numBlocks,
                    out double scale,
                    out bool rotation
                );
                if (rs != Result.Success)
                {
                    return rs;
                }

                // Turn redraw off for performance
                doc.Views.RedrawEnabled = false;

                // convert to a compatible mesh, low poly and triangles only
                Mesh mesh = convertToMesh(surface);
                if (mesh == null)
                {
                    RhinoApp.WriteLine("Failed to convert surface to mesh");
                    return Result.Failure;
                }

                // scatter points onto mesh
                Random rand = new Random();
                Point3d[] points = scatterPointsOnMesh(mesh, numBlocks, rand);
                if (points.Length == 0)
                {
                    RhinoApp.WriteLine("Surface has no area to scatter on");
                    return Result.Failure;
                }

                // Add blocks at points
                addBlocksAtPoints(points, blocks, rotation, scale, rand, doc);

                RhinoApp.WriteLine($"Scattered {points.Length} blocks");
                return Result.Success;
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine($"Failed to execute: {ex.Message}");
                return Result.Failure;
            }
            finally
            {
                doc.Views.RedrawEnabled = true;
                doc.Views.Redraw();
            }
        }

        /// <summary>
        /// Add a block instance at each point, sharing the points evenly between the chosen blocks
        /// </summary>
        private static void addBlocksAtPoints(Point3d[] points, ObjRef[] blocks, bool rotation, double scale, Random rand, RhinoDoc doc)
        {
            int[] definitions = blocks
                .Select(b => b.Object())
                .OfType<InstanceObject>()
                .Select(b => b.InstanceDefinition.Index)
                .ToArray();

            // Points are in random order, so taking blocks in turn randomizes placement
            for (int i = 0; i < points.Length; i++)
            {
                var transform = Transform.Translation(points[i] - Point3d.Origin);

                // if user wants rotation add that to the transform
                if (rotation)
                {
                    double angle = rand.NextDouble() * 2 * Math.PI;
                    transform = transform * Transform.Rotation(angle, Point3d.Origin);
                }

                // if user wants random scaling add that to the transform
                if (scale != 0)
                {
                    var randScale = rand.NextDouble() * scale;
                    transform = transform * Transform.Scale(Point3d.Origin, randScale);
                }

                doc.Objects.AddInstanceObject(definitions[i % definitions.Length], transform);
            }
        }

        /// <summary>
        /// Get random points spread evenly over the area of a triangulated mesh
        /// </summary>
        private static Point3d[] scatterPointsOnMesh(Mesh mesh, int count, Random rand)
        {
            // Running total of area, so that a random area picks a triangle in proportion to its size
            var cumulativeArea = new double[mesh.Faces.Count];
            double totalArea = 0;
            for (int i = 0; i < cumulativeArea.Length; i++)
            {
                getTriangle(mesh, i, out Point3d a, out Vector3d ab, out Vector3d ac);
                totalArea += Vector3d.CrossProduct(ab, ac).Length / 2;
                cumulativeArea[i] = totalArea;
            }
            if (totalArea <= 0)
                return new Point3d[0];

            var points = new Point3d[count];
            for (int i = 0; i < count; i++)
            {
                int face = Array.BinarySearch(cumulativeArea, rand.NextDouble() * totalArea);
                if (face < 0)
                    face = Math.Min(~face, cumulativeArea.Length - 1);
                getTriangle(mesh, face, out Point3d a, out Vector3d ab, out Vector3d ac);

                // random point in the parallelogram, flipped back if outside the triangle
                double rand1 = rand.NextDouble();
                double rand2 = rand.NextDouble();
                if (rand1 + rand2 > 1)
                {
                    rand1 = 1 - rand1;
                    rand2 = 1 - rand2;
                }
                points[i] = a + rand1 * ab + rand2 * ac;
            }
            return points;
        }

        private static void getTriangle(Mesh mesh, int face, out Point3d a, out Vector3d ab, out Vector3d ac)
        {
            MeshFace meshFace = mesh.Faces[face];
            a = mesh.Vertices.Point3dAt(meshFace.A);
            ab = mesh.Vertices.Point3dAt(meshFace.B) - a;
            ac = mesh.Vertices.Point3dAt(meshFace.C) - a;
        }

        /// <summary>
        /// Converts a surface or brep into a mesh
        /// </summary>
        /// <param name="surface"></param>
        /// <returns>
        /// returns a mesh if successful, null if failed
        /// </returns>
        private static Rhino.Geometry.Mesh convertToMesh(ObjRef surface)
        {
            var isMesh = surface.Object().Geometry.ObjectType == ObjectType.Mesh;
            Mesh mesh = new Mesh();

            if (isMesh == true)
            {
                // work on a copy so the mesh in the model is not changed
                mesh = ((Mesh)surface.Object().Geometry).DuplicateMesh();
                mesh.Faces.ConvertQuadsToTriangles();
            }
            else
            {
                RhinoObject surfaceObj = surface.Object();

                // convert geometry to brep
                if (surfaceObj.Geometry.HasBrepForm == false)
                {
                    RhinoApp.WriteLine("Failed to convert surface to mesh");
                    return null;
                }
                Brep surfaceBrep = Brep.TryConvertBrep(surfaceObj.Geometry);

                // Convert to mesh and rebuild mesh faces into single mesh
                Mesh[] meshParts = Mesh.CreateFromBrep(surfaceBrep, MeshingParameters.FastRenderMesh);
                foreach (var i in meshParts)
                {
                    mesh.Append(i);
                }

                // triangulate mesh to remove any quads
                // this is done so that the scatter formula works correctly
                var rc = mesh.Faces.ConvertQuadsToTriangles();
                if (mesh == null || rc != true)
                {
                    RhinoApp.WriteLine("Failed to convert surface to mesh");
                    return null;
                }
            }

            return mesh;
        }

        /// <summary>
        /// Gets user options for the scatter command
        /// </summary>
        /// <param name="surface"></param>
        /// <param name="blocks"></param>
        /// <param name="numBlocks"></param>
        /// <param name="scale"></param>
        /// <param name="rotation"></param>
        /// <returns></returns>
        private static Result getUserOptions(
            out ObjRef surface,
            out ObjRef[] blocks,
            out int numBlocks,
            out double scale,
            out bool rotation
        )
        {
            surface = null;
            blocks = null;
            numBlocks = 0;
            scale = 0;
            rotation = false;

            // Select surface to scatter on
            ObjRef surfaceChoice;
            Result r1 = RhinoGet.GetOneObject(
                "Select surface to scatter on",
                false,
                ObjectType.Surface | ObjectType.Brep | ObjectType.Mesh,
                out surfaceChoice
            );
            if (r1 != Result.Success)
                return r1;
            surface = surfaceChoice;

            // Select blocks to scatter
            ObjRef[] blockRefs;
            Result r2 = RhinoGet.GetMultipleObjects(
                "Select blocks to scatter",
                false,
                ObjectType.InstanceReference,
                out blockRefs
            );
            if (r2 != Result.Success)
                return r2;
            blocks = blockRefs;

            // get int of blocks to scatter
            int numChoice = 100;
            Result r3 = RhinoGet.GetInteger(
                "Enter number of blocks to scatter",
                true,
                ref numChoice,
                1,
                10000
            );
            if (r3 != Result.Success)
                return r3;
            numBlocks = numChoice;

            // get double for scaling of objects
            double scaleChoice = 0;
            Result r4 = RhinoGet.GetNumber(
                "Enter scale multiplyer (0 for no scaling)",
                true,
                ref scaleChoice,
                0,
                1000
            );
            if (r4 != Result.Success)
                return r4;
            scale = scaleChoice;

            // get user input for yes or no on rotation
            bool rotationChoice = true;
            Result r5 = RhinoGet.GetBool("Rotate Objects?", true, "No", "Yes", ref rotationChoice);
            if (r5 != Result.Success)
                return r5;
            rotation = rotationChoice;

            return Result.Success;
        }
    }
}
