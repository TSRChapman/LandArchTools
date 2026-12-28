using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Rhino;
using Rhino.Commands;
using Rhino.Geometry;

namespace LandArchTools.Commands
{
    public class ImportNearMapsCommand : Command
    {
        public ImportNearMapsCommand()
        {
            Instance = this;
        }

        ///<summary>The only instance of this command.</summary>
        public static ImportNearMapsCommand Instance { get; private set; }

        ///<returns>The command name as it appears on the Rhino command line.</returns>
        public override string EnglishName => "ImportJpgWorldFile";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            try
            {
                // Get JGW file
                if (!OpenFileDialog("Select JGW file", "World Files (*.jgw;*.jpgw;*.jpegw;*.wld)|*.jgw;*.jpgw;*.jpegw;*.wld|All Files (*.*)|*.*", out string jgwPath))
                    return Result.Cancel;

                // Get JPG file
                if (!OpenFileDialog("Select JPG image file", "JPG Files (*.jpg;*.jpeg)|*.jpg;*.jpeg|All Files (*.*)|*.*", out string jpgPath))
                    return Result.Cancel;

                return Import(doc, jgwPath, jpgPath);
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine($"Failed to execute: {ex.Message}");
                return Result.Failure;
            }
        }

        /// <summary>
        /// Places an image using the position and pixel size in a world file, which are taken to be in meters
        /// </summary>
        internal static Result Import(RhinoDoc doc, string worldFilePath, string imagePath)
        {
            UnitSystem units = doc.ModelUnitSystem;
            if (units == UnitSystem.None || units == UnitSystem.Unset || units == UnitSystem.CustomUnits)
            {
                RhinoApp.WriteLine("Set the model units before importing, this tool cannot be used in a model with no units or custom units");
                return Result.Failure;
            }
            double scale = RhinoMath.UnitScale(UnitSystem.Meters, units);

            if (!TryReadWorldFile(worldFilePath, out double[] world, out string error))
            {
                RhinoApp.WriteLine($"Failed to read world file: {error}");
                return Result.Failure;
            }

            if (!TryGetImageSize(imagePath, out int pixelWidth, out int pixelHeight))
                return Result.Failure;

            // World files hold the pixel size and the location of the centre of the top left pixel
            double pixelX = world[0];
            double pixelY = -world[3];
            double left = world[4] - pixelX / 2;
            double top = world[5] + pixelY / 2;
            double width = pixelWidth * pixelX * scale;
            double height = pixelHeight * pixelY * scale;

            // Create picture frame, its origin is the bottom left corner
            var origin = new Point3d(left * scale, top * scale - height, 0);
            var picturePlane = new Plane(origin, Vector3d.XAxis, Vector3d.YAxis);
            Guid id = doc.Objects.AddPictureFrame(picturePlane, imagePath, false, width, height, true, true);
            if (id == Guid.Empty)
            {
                RhinoApp.WriteLine("Rhino could not create a picture from this image");
                return Result.Failure;
            }

            // The image can be a long way from the current view
            doc.Views.ActiveView?.ActiveViewport.ZoomBoundingBox(
                new BoundingBox(origin, origin + new Vector3d(width, height, 0)));
            doc.Views.Redraw();

            RhinoApp.WriteLine($"Image placed with its top left corner at E {left:0.###} N {top:0.###}, world file units taken as meters");
            return Result.Success;
        }

        /// <summary>
        /// Reads the six values of a world file and checks they can be used to place an image
        /// </summary>
        internal static bool TryReadWorldFile(string path, out double[] values, out string error)
        {
            values = null;
            error = null;

            var numbers = new List<double>();
            foreach (string line in File.ReadAllLines(path))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                // World files use a decimal point whatever the regional settings of this computer are.
                // Some software wrongly writes a decimal comma, so accept that too.
                string text = line.Trim().Replace(',', '.');
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
                {
                    error = $"\"{line.Trim()}\" is not a number";
                    return false;
                }
                numbers.Add(number);
                if (numbers.Count == 6)
                    break;
            }

            if (numbers.Count < 6)
            {
                error = $"expected 6 values but found {numbers.Count}";
                return false;
            }

            double pixelX = numbers[0];
            double pixelY = -numbers[3];
            if (Math.Abs(numbers[1]) > Math.Abs(pixelX) * 1e-6 || Math.Abs(numbers[2]) > Math.Abs(pixelX) * 1e-6)
            {
                error = "rotated images are not supported";
                return false;
            }
            if (!(pixelX > 0) || !(pixelY > 0))
            {
                error = "the pixel size is not valid for a north-up image";
                return false;
            }
            if (pixelX < 0.001 && Math.Abs(numbers[4]) <= 180 && Math.Abs(numbers[5]) <= 90)
            {
                error = "it appears to be in latitude/longitude degrees, export the image in a projected coordinate system in meters (eg MGA)";
                return false;
            }

            values = numbers.ToArray();
            return true;
        }

        private static bool OpenFileDialog(string title, string filter, out string filePath)
        {
            var fd = new Rhino.UI.OpenFileDialog { Title = title, Filter = filter };
            filePath = fd.ShowOpenDialog() ? fd.FileName : null;
            return !string.IsNullOrEmpty(filePath);
        }

        private static bool TryGetImageSize(string path, out int width, out int height)
        {
            try
            {
                // The size is in the JPG header, so large images do not need to be decoded
                if (TryReadJpegSize(path, out width, out height))
                    return true;

                using (var image = new Eto.Drawing.Bitmap(path))
                {
                    width = image.Width;
                    height = image.Height;
                    return width > 0 && height > 0;
                }
            }
            catch (Exception ex)
            {
                RhinoApp.WriteLine($"Error reading image: {ex.Message}");
                width = height = 0;
                return false;
            }
        }

        internal static bool TryReadJpegSize(string path, out int width, out int height)
        {
            width = height = 0;
            using (var stream = File.OpenRead(path))
            {
                if (stream.ReadByte() != 0xFF || stream.ReadByte() != 0xD8)
                    return false;

                while (true)
                {
                    // Find the next marker, which can be padded with any number of 0xFF
                    int marker = stream.ReadByte();
                    if (marker != 0xFF)
                        return false;
                    while (marker == 0xFF)
                        marker = stream.ReadByte();
                    if (marker < 0)
                        return false;

                    int length = ReadUInt16(stream);
                    if (length < 2)
                        return false;

                    // Start of frame markers hold the image size
                    bool isFrame = marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC;
                    if (isFrame)
                    {
                        stream.ReadByte(); // Bits per sample
                        height = ReadUInt16(stream);
                        width = ReadUInt16(stream);
                        return width > 0 && height > 0;
                    }
                    stream.Seek(length - 2, SeekOrigin.Current);
                }
            }
        }

        private static int ReadUInt16(Stream stream)
        {
            int high = stream.ReadByte();
            int low = stream.ReadByte();
            return high < 0 || low < 0 ? -1 : (high << 8) | low;
        }
    }
}
