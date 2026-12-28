using System;
using System.Globalization;
using LandArchTools.Utilities;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace LandArchTools.Commands
{
    public class RestoreWorldCoordinateCommand : Command
    {
        public RestoreWorldCoordinateCommand()
        {
            Instance = this;
        }

        ///<summary>The only instance of this command.</summary>
        public static RestoreWorldCoordinateCommand Instance { get; private set; }

        ///<returns>The command name as it appears on the Rhino command line.</returns>
        public override string EnglishName => "RestoreWorldCoordinate";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            try
            {
                RhinoObject marker = originHelper.FindMarker(doc);
                if (marker == null)
                {
                    RhinoApp.WriteLine("Origin marker not found. Has TruncateWorldCoordinate been run?");
                    return Result.Failure;
                }

                // Parse coordinates from marker
                if (!TryParseCoordinate(marker.Attributes.GetUserString("E"), out double easting)
                    || !TryParseCoordinate(marker.Attributes.GetUserString("N"), out double northing))
                {
                    RhinoApp.WriteLine("Failed to parse coordinates from origin marker");
                    return Result.Failure;
                }

                doc.Views.RedrawEnabled = false;

                // Move all objects back to original position
                Point3d markerPoint = marker.Geometry is TextDot dot
                    ? dot.Point
                    : marker.Geometry.GetBoundingBox(true).Center;
                var vector = new Vector3d(easting - markerPoint.X, northing - markerPoint.Y, 0);

                // Files truncated by an older version can have objects that were left at world
                // coordinates, only move those that are closer to the marker
                Func<RhinoObject, bool> filter = null;
                if (marker.Attributes.GetUserString(originHelper.MovedAllKey) == null)
                {
                    Point3d worldPoint = markerPoint + vector;
                    filter = obj =>
                    {
                        Point3d center = obj.Geometry.GetBoundingBox(true).Center;
                        return center.DistanceTo(markerPoint) < center.DistanceTo(worldPoint);
                    };
                }

                int failed = originHelper.MoveAll(doc, vector, filter);
                if (failed > 0)
                    RhinoApp.WriteLine($"Warning: {failed} objects could not be moved");

                // Delete origin layer and its objects, the current layer cannot be deleted
                Layer originLayer = doc.Layers.FindName(originHelper.LayerName);
                if (originLayer != null)
                {
                    if (doc.Layers.CurrentLayerIndex == originLayer.Index)
                    {
                        int defaultIndex = doc.Layers.FindName("Default")?.Index
                            ?? doc.Layers.Add("Default", System.Drawing.Color.Black);
                        doc.Layers.SetCurrentLayerIndex(defaultIndex, true);
                    }
                    if (!doc.Layers.Purge(originLayer.Index, true))
                        RhinoApp.WriteLine($"Warning: the {originHelper.LayerName} layer could not be deleted");
                }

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

        private static bool TryParseCoordinate(string text, out double value)
        {
            // Older versions saved the coordinate using the regional settings of the computer
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
        }
    }
}