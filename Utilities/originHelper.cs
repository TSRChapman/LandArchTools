using System;
using System.Collections.Generic;
using System.Linq;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;

namespace LandArchTools.Utilities
{
    /// <summary>
    /// Shared by the Truncate and Restore World Coordinate commands
    /// </summary>
    public static class originHelper
    {
        public const string LayerName = "_ORIGIN_";
        public const string MarkerName = "_ORIGIN_POINT_";

        // Saved on the marker when every object was moved. Version 2.0.4 and earlier did not
        // save this, and left blocks, lights, hidden and locked objects at world coordinates.
        public const string MovedAllKey = "MovedAll";

        /// <summary>
        /// Every object in the model, including hidden and locked objects and lights
        /// </summary>
        private static List<RhinoObject> AllObjects(RhinoDoc doc)
        {
            return doc.Objects.GetObjectList(new ObjectEnumeratorSettings
            {
                NormalObjects = true,
                LockedObjects = true,
                HiddenObjects = true,
                IncludeLights = true,
                IncludeGrips = false
            }).ToList();
        }

        /// <summary>
        /// Finds the marker left by TruncateWorldCoordinate, null if there is none
        /// </summary>
        public static RhinoObject FindMarker(RhinoDoc doc)
        {
            return AllObjects(doc).FirstOrDefault(o => o.Attributes.GetUserString("type") == MarkerName);
        }

        /// <summary>
        /// Moves every object in the model, returns the number that could not be moved
        /// </summary>
        public static int MoveAll(RhinoDoc doc, Vector3d vector, Func<RhinoObject, bool> filter = null)
        {
            Transform xform = Transform.Translation(vector);
            return AllObjects(doc).Count(o => (filter == null || filter(o)) && doc.Objects.Transform(o.Id, xform, true) == Guid.Empty);
        }
    }
}
