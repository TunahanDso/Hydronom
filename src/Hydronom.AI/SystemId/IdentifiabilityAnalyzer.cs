using System;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.AI.SystemId;

public sealed record IdentifiabilityParameterResult(
    string ParameterName,
    string Unit,
    bool Identifiable,
    double SensitivityNorm,
    double? CramérRaoStdBound,
    string Reason);

public sealed record IdentifiabilityAnalysisReport(
    int ParameterCount,
    int NumericalRank,
    double ConditionNumber,
    bool IsFullRankIdentifiable,
    IReadOnlyList<IdentifiabilityParameterResult> Parameters,
    IReadOnlyList<string> IdentifiableRatios,
    string ValidDataEnvelope);

/// <summary>
/// HYD-AC-11: Parameter identifiability &amp; Fisher-information uncertainty analyzer.
/// Evaluates scaled Jacobian rank &amp; condition number; NEVER publishes unique individual estimates
/// for singular / co-scaled parameters (e.g. mass vs thrust scale without independent reference!).
/// </summary>
public sealed class IdentifiabilityAnalyzer
{
    public IdentifiabilityAnalysisReport Analyze(
        IReadOnlyList<string> parameterNames,
        IReadOnlyList<string> units,
        double[,] sensitivityJacobian,
        double measurementNoiseStd,
        string validDataEnvelope,
        bool hasIndependentMassOrForceReference = false)
    {
        ArgumentNullException.ThrowIfNull(parameterNames);
        ArgumentNullException.ThrowIfNull(sensitivityJacobian);
        int rows = sensitivityJacobian.GetLength(0);
        int cols = sensitivityJacobian.GetLength(1);
        if (cols != parameterNames.Count || cols == 0 || rows == 0)
            throw new ArgumentException("Sensitivity Jacobian dimensions must match parameterNames.");

        // 1. Compute column norms and scale columns for conditioning check
        var colNorms = new double[cols];
        var scaled = new double[rows, cols];
        for (int j = 0; j < cols; j++)
        {
            double s = 0;
            for (int i = 0; i < rows; i++) s += sensitivityJacobian[i, j] * sensitivityJacobian[i, j];
            colNorms[j] = Math.Sqrt(s);
            if (colNorms[j] > 1e-12)
            {
                for (int i = 0; i < rows; i++) scaled[i, j] = sensitivityJacobian[i, j] / colNorms[j];
            }
        }

        // 2. Form scaled Gram matrix G = S^T S (symmetric positive semidefinite) and compute eigenvalues via Jacobi!
        var gram = new double[cols, cols];
        for (int a = 0; a < cols; a++)
        {
            for (int b = 0; b < cols; b++)
            {
                double sum = 0;
                for (int i = 0; i < rows; i++) sum += scaled[i, a] * scaled[i, b];
                gram[a, b] = sum;
            }
        }

        double[] eigenValues = ComputeSymmetricEigenvaluesJacobi(gram);
        Array.Sort(eigenValues);
        double maxEig = Math.Max(0.0, eigenValues[^1]);
        double minEig = Math.Max(0.0, eigenValues[0]);
        int rank = eigenValues.Count(ev => ev > 1e-4 * Math.Max(1.0, maxEig));
        double cond = minEig > 1e-12 ? Math.Sqrt(maxEig / minEig) : double.PositiveInfinity;
        bool fullRank = rank == cols && cond < 1e3;

        // Detect collinear pairs in scaled Gram matrix (|G_ab| > 0.995)
        var collinearFlags = new bool[cols];
        var ratios = new List<string>();
        for (int a = 0; a < cols; a++)
        {
            for (int b = a + 1; b < cols; b++)
            {
                if (Math.Abs(gram[a, b]) > 0.995 && !hasIndependentMassOrForceReference)
                {
                    collinearFlags[a] = true;
                    collinearFlags[b] = true;
                    ratios.Add($"{parameterNames[a]}/{parameterNames[b]}");
                }
            }
        }

        var results = new List<IdentifiabilityParameterResult>(cols);
        double sigma2 = Math.Max(1e-12, measurementNoiseStd * measurementNoiseStd);
        for (int j = 0; j < cols; j++)
        {
            bool zeroSens = colNorms[j] <= 1e-9;
            bool unidentifiable = zeroSens || collinearFlags[j] || !fullRank;
            double? crStd = unidentifiable ? null : Math.Sqrt(sigma2) / colNorms[j];
            string reason = zeroSens
                ? "ZERO_SENSITIVITY_IN_OBSERVED_DATA"
                : (collinearFlags[j]
                    ? "CO_SCALED_COLLINEAR_REQUIRES_INDEPENDENT_REFERENCE"
                    : (fullRank ? "IDENTIFIABLE_WITHIN_ENVELOPE" : "ILL_CONDITIONED_FISHER_MATRIX"));

            results.Add(new IdentifiabilityParameterResult(
                parameterNames[j],
                j < units.Count ? units[j] : "1",
                !unidentifiable,
                colNorms[j],
                crStd,
                reason));
        }

        return new IdentifiabilityAnalysisReport(
            cols, rank, cond, fullRank && !collinearFlags.Any(f => f), results, ratios, validDataEnvelope);
    }

    private static double[] ComputeSymmetricEigenvaluesJacobi(double[,] matrix)
    {
        int n = matrix.GetLength(0);
        var a = (double[,])matrix.Clone();
        for (int iter = 0; iter < 60 * n * n; iter++)
        {
            int p = 0, q = 1;
            double maxOff = 0.0;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    double v = Math.Abs(a[i, j]);
                    if (v > maxOff) { maxOff = v; p = i; q = j; }
                }
            }
            if (maxOff < 1e-12) break;
            double app = a[p, p], aqq = a[q, q], apq = a[p, q];
            double phi = 0.5 * Math.Atan2(2.0 * apq, aqq - app);
            double c = Math.Cos(phi), s = Math.Sin(phi);
            for (int i = 0; i < n; i++)
            {
                if (i == p || i == q) continue;
                double aip = a[i, p], aiq = a[i, q];
                a[i, p] = a[p, i] = c * aip - s * aiq;
                a[i, q] = a[q, i] = s * aip + c * aiq;
            }
            a[p, p] = c * c * app - 2 * s * c * apq + s * s * aqq;
            a[q, q] = s * s * app + 2 * s * c * apq + c * c * aqq;
            a[p, q] = a[q, p] = 0.0;
        }
        var eigs = new double[n];
        for (int i = 0; i < n; i++) eigs[i] = a[i, i];
        return eigs;
    }
}
