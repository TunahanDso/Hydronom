using System;
using Hydronom.Core.Domain;

namespace Hydronom.Core.Fusion.Models;

/// <summary>
/// Immutable 9x9 symmetric positive semi-definite (PSD) navigation state covariance matrix
/// over [px, py, pz, vx, vy, vz, roll, pitch, yaw] in SI units (m, m/s, rad) (HYD-F05-02).
/// </summary>
public sealed class StateCovariance
{
    public const int Dimension = 9;
    private readonly double[] _matrix;

    private StateCovariance(double[] matrix)
    {
        _matrix = matrix;
    }

    public double this[int row, int col]
    {
        get
        {
            if ((uint)row >= Dimension || (uint)col >= Dimension)
                throw new ArgumentOutOfRangeException(nameof(row));
            return _matrix[row * Dimension + col];
        }
    }

    public Vec3 PositionVarianceM2 => new(this[0, 0], this[1, 1], this[2, 2]);
    public Vec3 VelocityVarianceMps2 => new(this[3, 3], this[4, 4], this[5, 5]);
    public Vec3 AttitudeVarianceRad2 => new(this[6, 6], this[7, 7], this[8, 8]);

    public Vec3 PositionStdDevM => new(
        Math.Sqrt(Math.Max(0.0, this[0, 0])),
        Math.Sqrt(Math.Max(0.0, this[1, 1])),
        Math.Sqrt(Math.Max(0.0, this[2, 2])));

    public double Trace
    {
        get
        {
            double tr = 0.0;
            for (int i = 0; i < Dimension; i++) tr += this[i, i];
            return tr;
        }
    }

    public static StateCovariance Diagonal(
        double posVarX, double posVarY, double posVarZ,
        double velVarX, double velVarY, double velVarZ,
        double rollVar, double pitchVar, double yawVar)
    {
        double[] diag = { posVarX, posVarY, posVarZ, velVarX, velVarY, velVarZ, rollVar, pitchVar, yawVar };
        var flat = new double[Dimension * Dimension];
        for (int i = 0; i < Dimension; i++)
        {
            if (!double.IsFinite(diag[i]) || diag[i] < 0.0)
                throw new ArgumentOutOfRangeException(nameof(posVarX), $"Diagonal variance[{i}] must be finite and non-negative.");
            flat[i * Dimension + i] = diag[i];
        }
        return new StateCovariance(flat);
    }

    public static StateCovariance FromMatrix(double[,] matrix, bool enforceSymmetry = false)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        if (matrix.GetLength(0) != Dimension || matrix.GetLength(1) != Dimension)
            throw new ArgumentException($"Covariance matrix must be {Dimension}x{Dimension}.", nameof(matrix));

        var flat = new double[Dimension * Dimension];
        for (int r = 0; r < Dimension; r++)
        {
            for (int c = 0; c < Dimension; c++)
            {
                double v = matrix[r, c];
                if (!double.IsFinite(v))
                    throw new ArgumentException($"Covariance entry ({r},{c}) must be finite.", nameof(matrix));
                flat[r * Dimension + c] = v;
            }
        }

        if (enforceSymmetry)
        {
            for (int r = 0; r < Dimension; r++)
            {
                for (int c = r + 1; c < Dimension; c++)
                {
                    double avg = 0.5 * (flat[r * Dimension + c] + flat[c * Dimension + r]);
                    flat[r * Dimension + c] = avg;
                    flat[c * Dimension + r] = avg;
                }
            }
        }

        var cov = new StateCovariance(flat);
        if (!cov.IsSymmetric())
            throw new ArgumentException("Covariance matrix must be symmetric.", nameof(matrix));
        if (!cov.IsPositiveSemiDefinite())
            throw new ArgumentException("Covariance matrix must be positive semi-definite.", nameof(matrix));
        return cov;
    }

    public double[,] ToMatrix()
    {
        var result = new double[Dimension, Dimension];
        for (int r = 0; r < Dimension; r++)
            for (int c = 0; c < Dimension; c++)
                result[r, c] = _matrix[r * Dimension + c];
        return result;
    }

    public bool IsSymmetric(double tolerance = 1e-10)
    {
        for (int r = 0; r < Dimension; r++)
        {
            for (int c = r + 1; c < Dimension; c++)
            {
                if (Math.Abs(this[r, c] - this[c, r]) > tolerance)
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Verifies positive semi-definiteness via Cholesky factorization with tiny jitter tolerance.
    /// </summary>
    public bool IsPositiveSemiDefinite(double jitterTolerance = 1e-11)
    {
        if (!IsSymmetric())
            return false;

        for (int i = 0; i < Dimension; i++)
        {
            if (this[i, i] < -jitterTolerance)
                return false;
        }

        return TryCholesky(jitterTolerance, out _);
    }

    /// <summary>
    /// Computes Normalized Estimation Error Squared (NEES) = e^T P^-1 e for the full 9D state or a 3D position sub-vector.
    /// </summary>
    public double ComputePositionNees(Vec3 positionErrorM)
    {
        // Exact 3x3 Cholesky solve on top-left position block
        double p00 = this[0, 0], p01 = this[0, 1], p02 = this[0, 2];
        double p11 = this[1, 1], p12 = this[1, 2], p22 = this[2, 2];

        double l00 = Math.Sqrt(Math.Max(1e-12, p00));
        double l10 = p01 / l00;
        double l20 = p02 / l00;
        double l11 = Math.Sqrt(Math.Max(1e-12, p11 - l10 * l10));
        double l21 = (p12 - l20 * l10) / l11;
        double l22 = Math.Sqrt(Math.Max(1e-12, p22 - l20 * l20 - l21 * l21));

        // Solve L * y = e
        double y0 = positionErrorM.X / l00;
        double y1 = (positionErrorM.Y - l10 * y0) / l11;
        double y2 = (positionErrorM.Z - l20 * y0 - l21 * y1) / l22;

        return y0 * y0 + y1 * y1 + y2 * y2;
    }

    private bool TryCholesky(double jitter, out double[,] lower)
    {
        lower = new double[Dimension, Dimension];
        for (int i = 0; i < Dimension; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double sum = this[i, j] + (i == j ? jitter : 0.0);
                for (int k = 0; k < j; k++)
                    sum -= lower[i, k] * lower[j, k];

                if (i == j)
                {
                    if (sum < 0.0 || !double.IsFinite(sum))
                        return false;
                    lower[i, j] = Math.Sqrt(sum);
                }
                else
                {
                    if (lower[j, j] <= 0.0)
                        return false;
                    lower[i, j] = sum / lower[j, j];
                }
            }
        }
        return true;
    }
}
