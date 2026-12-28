using System;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;

namespace LandArchTools.Commands
{
    public class FaceCameraCommand : Command
    {
        public FaceCameraCommand()
        {
            Instance = this;
        }

        ///<summary>The only instance of the MyCommand command.</summary>
        public static FaceCameraCommand Instance { get; private set; }

        public override string EnglishName => "FaceCamera";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            try
            {
                Result r1 = getUserOptions(out ObjRef[] surfaces);
                if (r1 != Result.Success)
                    return r1;

                rotateSurfaces(surfaces, doc);

                doc.Views.Redraw();
                return Result.Success;
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine($"Failed to execute: {ex.Message}");
                return Result.Failure;
            }
        }

        private static Result rotateSurfaces(ObjRef[] surfaces, RhinoDoc doc)
        {
            // get camera location
            Point3d cameraPt = doc.Views.ActiveView.ActiveViewport.CameraLocation;
            int skipped = 0;

            foreach (ObjRef surface in surfaces)
            {
                // get surface object
                Surface srf = surface.Surface();
                if (srf == null)
                {
                    skipped++;
                    continue;
                }

                // get midpoint and normal of surface
                double u = srf.Domain(0).Mid;
                double v = srf.Domain(1).Mid;
                Point3d midPt = srf.PointAt(u, v);
                Vector3d normal = srf.NormalAt(u, v);

                // only the direction in plan matters, horizontal surfaces and those directly
                // above or below the camera have none
                Vector3d toCamera = cameraPt - midPt;
                normal.Z = 0;
                toCamera.Z = 0;
                if (normal.Length < 1e-6 || toCamera.Length < 1e-6)
                {
                    skipped++;
                    continue;
                }

                // rotate about the vertical axis so the front of the surface faces the camera
                double angle = Math.Atan2(toCamera.Y, toCamera.X) - Math.Atan2(normal.Y, normal.X);
                Transform rotation = Transform.Rotation(angle, Vector3d.ZAxis, midPt);
                doc.Objects.Transform(surface, rotation, true);
            }

            if (skipped > 0)
                RhinoApp.WriteLine($"Skipped {skipped} surfaces that cannot be turned towards the camera");

            return Result.Success;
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
        private static Result getUserOptions(out ObjRef[] surface)
        {
            surface = null;

            // Select surface to scatter on
            ObjRef[] surfaceChoice;
            Result r1 = RhinoGet.GetMultipleObjects(
                "Select surfaces to face towards camera",
                false,
                ObjectType.Surface,
                out surfaceChoice
            );

            if (r1 != Result.Success)
                return r1;

            surface = surfaceChoice;
            return Result.Success;
        }
    }
}
