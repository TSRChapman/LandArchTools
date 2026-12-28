using System;
using System.Collections.Generic;
using Rhino;
using Rhino.Commands;
using Rhino.DocObjects;
using Rhino.Geometry;
using Rhino.Input;
using Rhino.Input.Custom;

namespace LandArchTools.Commands
{
    public class GradeCurveCommand : Command
    {
        // Limits on how far the curve is refined to hold the grade
        private const int MaxRefinePasses = 12;
        private const int MaxAddedPoints = 2000;
        private const int SamplesPerSpan = 8;

        public GradeCurveCommand()
        {
            Instance = this;
        }

        ///<summary>The only instance of the MyCommand command.</summary>
        public static GradeCurveCommand Instance { get; private set; }

        public override string EnglishName => "GradeCurve";

        protected override Result RunCommand(RhinoDoc doc, RunMode mode)
        {
            Result rc = RhinoGet.GetOneObject("Select curve to grade", false, ObjectType.Curve, out ObjRef objRef);
            if (rc != Result.Success)
                return rc;

            Curve curve = objRef.Curve();
            if (curve == null)
                return Result.Failure;

            // Get the grade or height from the user
            rc = GetUserInput(out double grade, out double height);
            if (rc != Result.Success)
                return rc;

            NurbsCurve gradedCurve = CreateGradedCurve(
                curve, grade, height, doc.ModelAbsoluteTolerance, out double maxError);
            if (gradedCurve == null)
            {
                RhinoApp.WriteLine("Curve could not be graded. It must have some length in plan.");
                return Result.Failure;
            }

            if (doc.Objects.AddCurve(gradedCurve) == Guid.Empty)
            {
                RhinoApp.WriteLine("Failed to add the graded curve.");
                return Result.Failure;
            }

            if (maxError > doc.ModelAbsoluteTolerance)
                RhinoApp.WriteLine($"Warning: graded curve deviates from the target level by up to {maxError:0.####} units.");
            if (curve.IsClosed)
                RhinoApp.WriteLine("Note: a graded closed curve finishes at a different level to its start, so the result is open.");

            doc.Views.Redraw();
            return Result.Success;
        }

        private static Result GetUserInput(out double grade, out double height)
        {
            height = 0;

            Result rc = GetNumber("Enter grade ratio number (1:x, negative for downhill), or ENTER for height", out grade);
            if (rc != Result.Success || grade != 0)
                return rc;

            rc = GetNumber("Enter height (negative for downhill)", out height);
            if (rc == Result.Success && height == 0)
            {
                RhinoApp.WriteLine("Invalid input for grade or height.");
                return Result.Failure;
            }
            return rc;
        }

        // Gets a number, ENTER returns Success with a value of 0 and ESC returns Cancel
        private static Result GetNumber(string prompt, out double value)
        {
            value = 0;
            var gn = new GetNumber();
            gn.SetCommandPrompt(prompt);
            gn.AcceptNothing(true);
            GetResult result = gn.Get();
            if (result == GetResult.Nothing)
                return Result.Success;
            if (result != GetResult.Number)
                return gn.CommandResult() == Result.Success ? Result.Cancel : gn.CommandResult();
            value = gn.Number();
            return Result.Success;
        }

        /// <summary>
        /// Creates a copy of a curve that has the same plan shape, starts at the same level and rises
        /// evenly along its plan length.
        /// </summary>
        /// <param name="curve">Curve of any type</param>
        /// <param name="grade">Grade ratio as 1:grade, or 0 to use height</param>
        /// <param name="height">Total rise, used when grade is 0</param>
        /// <param name="tolerance">Allowed deviation from the target level</param>
        /// <param name="maxError">Largest deviation found in the result</param>
        /// <returns>The graded curve, or null if the curve cannot be graded</returns>
        internal static NurbsCurve CreateGradedCurve(
            Curve curve, double grade, double height, double tolerance, out double maxError)
        {
            maxError = 0;
            double startZ = curve.PointAtStart.Z;

            // Work on a flat version of the curve so that lengths are plan lengths
            NurbsCurve nurbs = curve.ToNurbsCurve();
            if (nurbs == null || !nurbs.Transform(Transform.PlanarProjection(Plane.WorldXY)))
                return null;

            // Periodic curves have control points that wrap past the seam, clamping keeps the shape
            // and gives independent start and end points
            nurbs.Knots.ClampEnd(CurveEnd.Both);

            double planLength = nurbs.GetLength();
            if (planLength <= tolerance)
                return null;

            double risePerLength = grade != 0 ? 1.0 / grade : height / planLength;

            // Aim well inside the tolerance so the local grade is also even
            double target = tolerance * 0.1;
            int maxPoints = nurbs.Points.Count + MaxAddedPoints;

            for (int pass = 0; ; pass++)
            {
                if (!SetLevels(nurbs, startZ, risePerLength))
                    return null;

                List<double> newKnots = FindInaccurateSpans(nurbs, startZ, risePerLength, target, out maxError);
                if (newKnots.Count == 0
                    || pass == MaxRefinePasses
                    || nurbs.Points.Count + newKnots.Count > maxPoints)
                    break;

                // Inserting knots adds control points without changing the plan shape
                foreach (double knot in newKnots)
                    nurbs.Knots.InsertKnot(knot);
            }

            return nurbs;
        }

        // Moves the control points in Z only, so the curve is at the target level at each Greville parameter
        private static bool SetLevels(NurbsCurve curve, double startZ, double risePerLength)
        {
            int count = curve.Points.Count;
            int degree = curve.Degree;

            var parameters = new double[count];
            for (int i = 0; i < count; i++)
                parameters[i] = curve.GrevilleParameter(i);
            double[] lengths = PlanLengths(curve, parameters);

            var points = new Point4d[count];
            for (int i = 0; i < count; i++)
                curve.Points.GetPoint(i, out points[i]);

            // Each row only involves the control points near its parameter, so store a band of the matrix.
            // band[row, degree + column - row]
            var band = new double[count, 2 * degree + 1];
            var levels = new double[count];
            for (int row = 0; row < count; row++)
            {
                double[] basis = BasisFunctions(curve, parameters[row], out int first);
                double weight = 0;
                for (int j = 0; j <= degree; j++)
                {
                    int offset = degree + first + j - row;
                    if (offset >= 0 && offset <= 2 * degree)
                        band[row, offset] = basis[j];
                    weight += basis[j] * points[first + j].W;
                }
                levels[row] = (startZ + lengths[row] * risePerLength) * weight;
            }

            // Gaussian elimination, pivoting is not needed as B-spline collocation matrices are totally positive
            for (int pivot = 0; pivot < count; pivot++)
            {
                double diagonal = band[pivot, degree];
                if (Math.Abs(diagonal) < 1e-14)
                    return false;
                for (int row = pivot + 1; row < count && row <= pivot + degree; row++)
                {
                    double factor = band[row, degree + pivot - row] / diagonal;
                    if (factor == 0)
                        continue;
                    for (int column = pivot; column < count && column <= pivot + degree; column++)
                        band[row, degree + column - row] -= factor * band[pivot, degree + column - pivot];
                    levels[row] -= factor * levels[pivot];
                }
            }
            for (int row = count - 1; row >= 0; row--)
            {
                for (int column = row + 1; column < count && column <= row + degree; column++)
                    levels[row] -= band[row, degree + column - row] * levels[column];
                levels[row] /= band[row, degree];
            }

            // Points are homogeneous here, X, Y and weight are written back unchanged
            for (int i = 0; i < count; i++)
                curve.Points.SetPoint(i, points[i].X, points[i].Y, levels[i], points[i].W);
            return true;
        }

        // Compares the curve with the target level, returns the middle of each span that is out of tolerance
        private static List<double> FindInaccurateSpans(
            NurbsCurve curve, double startZ, double risePerLength, double tolerance, out double maxError)
        {
            maxError = 0;
            var result = new List<double>();

            var parameters = new List<double>();
            for (int span = 0; span < curve.SpanCount; span++)
            {
                Interval domain = curve.SpanDomain(span);
                for (int i = 1; i <= SamplesPerSpan; i++)
                    parameters.Add(domain.ParameterAt((double)i / (SamplesPerSpan + 1)));
            }
            double[] lengths = PlanLengths(curve, parameters);

            for (int span = 0; span < curve.SpanCount; span++)
            {
                double spanError = 0;
                for (int i = 0; i < SamplesPerSpan; i++)
                {
                    int index = span * SamplesPerSpan + i;
                    double level = startZ + lengths[index] * risePerLength;
                    spanError = Math.Max(spanError, Math.Abs(curve.PointAt(parameters[index]).Z - level));
                }
                if (spanError > tolerance)
                    result.Add(curve.SpanDomain(span).Mid);
                maxError = Math.Max(maxError, spanError);
            }
            return result;
        }

        // Plan length from the start of the curve to each parameter, parameters must be in ascending order
        private static double[] PlanLengths(NurbsCurve curve, IList<double> parameters)
        {
            var flat = (NurbsCurve)curve.Duplicate();
            flat.Transform(Transform.PlanarProjection(Plane.WorldXY));

            var lengths = new double[parameters.Count];
            double previous = flat.Domain.T0;
            double length = 0;
            for (int i = 0; i < lengths.Length; i++)
            {
                if (parameters[i] > previous)
                {
                    length += flat.GetLength(new Interval(previous, parameters[i]));
                    previous = parameters[i];
                }
                lengths[i] = length;
            }
            return lengths;
        }

        // Non-zero B-spline basis functions at a parameter, first is the index of the first control point used
        private static double[] BasisFunctions(NurbsCurve curve, double t, out int first)
        {
            var knots = curve.Knots;
            int degree = curve.Degree;

            // Rhino leaves out the first and last knot of the textbook definition, so the span
            // knots[k] to knots[k + 1] uses control points k - degree + 1 to k + 1
            int k = degree - 1;
            int last = curve.Points.Count - 2;
            while (k < last && t >= knots[k + 1])
                k++;
            while (k > degree - 1 && knots[k + 1] <= knots[k])
                k--;
            first = k - degree + 1;

            var basis = new double[degree + 1];
            basis[0] = 1;
            for (int j = 1; j <= degree; j++)
            {
                double saved = 0;
                for (int r = 0; r < j; r++)
                {
                    double right = knots[k + r + 1] - t;
                    double left = t - knots[k + 1 - j + r];
                    double value = basis[r] / (right + left);
                    basis[r] = saved + right * value;
                    saved = left * value;
                }
                basis[j] = saved;
            }
            return basis;
        }
    }
}
