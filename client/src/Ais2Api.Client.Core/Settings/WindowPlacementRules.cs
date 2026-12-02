// Copyright (c) 2026 Mana Nekoha (mananekoha114)
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Ais2Api.Client.Core.Settings;

/// <summary>
/// A monitor's usable work area in physical screen pixels together with its DPI scale factor,
/// matching Avalonia's <c>Screen.WorkingArea</c> and <c>Screen.Scaling</c>.
/// </summary>
public readonly record struct ScreenWorkArea(int X, int Y, int Width, int Height, double Scaling = 1.0);

/// <summary>
/// Pure rules for restoring a saved <see cref="WindowPlacement"/> onto the currently attached monitors
/// without letting the title bar or window fall off-screen.
/// </summary>
public static class WindowPlacementRules
{
    /// <summary>
    /// Fits <paramref name="saved"/> inside the best matching work area from <paramref name="screens"/>,
    /// returning <c>null</c> when the saved placement is missing/invalid or no usable screen is available.
    /// </summary>
    public static WindowPlacement? Clamp(
        WindowPlacement? saved,
        IReadOnlyList<ScreenWorkArea> screens,
        double minWidth = 420,
        double minHeight = 520)
    {
        if (saved is null ||
            screens is null ||
            screens.Count == 0 ||
            !IsPositiveFinite(saved.Width) ||
            !IsPositiveFinite(saved.Height))
        {
            return null;
        }

        if (!TrySelectTargetScreen(saved, screens, out ScreenWorkArea target))
        {
            return null;
        }

        double scaling = NormalizeScaling(target.Scaling);
        double workDipW = target.Width / scaling;
        double workDipH = target.Height / scaling;

        double safeMinW = minWidth > 0 && double.IsFinite(minWidth) ? minWidth : 0;
        double safeMinH = minHeight > 0 && double.IsFinite(minHeight) ? minHeight : 0;

        double width = Math.Clamp(saved.Width, Math.Min(safeMinW, workDipW), workDipW);
        double height = Math.Clamp(saved.Height, Math.Min(safeMinH, workDipH), workDipH);

        int pxW = (int)Math.Round(width * scaling);
        int pxH = (int)Math.Round(height * scaling);

        long maxXLong = Math.Max((long)target.X, (long)target.X + target.Width - pxW);
        long maxYLong = Math.Max((long)target.Y, (long)target.Y + target.Height - pxH);
        int maxX = (int)Math.Clamp(maxXLong, int.MinValue, int.MaxValue);
        int maxY = (int)Math.Clamp(maxYLong, int.MinValue, int.MaxValue);

        int x = Math.Clamp(saved.X, target.X, maxX);
        int y = Math.Clamp(saved.Y, target.Y, maxY);

        return new WindowPlacement
        {
            X = x,
            Y = y,
            Width = width,
            Height = height,
            Maximized = saved.Maximized,
        };
    }

    private static bool TrySelectTargetScreen(
        WindowPlacement saved,
        IReadOnlyList<ScreenWorkArea> screens,
        out ScreenWorkArea target)
    {
        bool foundValid = false;
        ScreenWorkArea firstValid = default;

        bool foundOverlap = false;
        double bestOverlapArea = 0;
        ScreenWorkArea bestOverlapScreen = default;

        double savedCenterX = saved.X + (saved.Width / 2.0);
        double savedCenterY = saved.Y + (saved.Height / 2.0);
        bool foundClosest = false;
        double bestDistanceSq = double.PositiveInfinity;
        ScreenWorkArea closestScreen = default;

        for (int i = 0; i < screens.Count; i++)
        {
            ScreenWorkArea screen = screens[i];
            if (screen.Width <= 0 || screen.Height <= 0)
            {
                continue;
            }

            if (!foundValid)
            {
                foundValid = true;
                firstValid = screen;
            }

            double scaling = NormalizeScaling(screen.Scaling);
            double savedPxW = Math.Round(saved.Width * scaling);
            double savedPxH = Math.Round(saved.Height * scaling);

            double overlapW = Math.Min(saved.X + savedPxW, (double)screen.X + screen.Width) - Math.Max(saved.X, screen.X);
            double overlapH = Math.Min(saved.Y + savedPxH, (double)screen.Y + screen.Height) - Math.Max(saved.Y, screen.Y);
            if (overlapW > 0 && overlapH > 0)
            {
                double area = overlapW * overlapH;
                if (area > bestOverlapArea)
                {
                    bestOverlapArea = area;
                    bestOverlapScreen = screen;
                    foundOverlap = true;
                }
            }

            double screenCenterX = screen.X + (screen.Width / 2.0);
            double screenCenterY = screen.Y + (screen.Height / 2.0);
            double dx = screenCenterX - savedCenterX;
            double dy = screenCenterY - savedCenterY;
            double distanceSq = (dx * dx) + (dy * dy);
            if (distanceSq < bestDistanceSq)
            {
                bestDistanceSq = distanceSq;
                closestScreen = screen;
                foundClosest = true;
            }
        }

        if (!foundValid)
        {
            target = default;
            return false;
        }

        target = foundOverlap
            ? bestOverlapScreen
            : foundClosest
                ? closestScreen
                : firstValid;
        return true;
    }

    private static double NormalizeScaling(double scaling) =>
        scaling > 0 && double.IsFinite(scaling) ? scaling : 1.0;

    private static bool IsPositiveFinite(double value) =>
        value > 0 && double.IsFinite(value);
}
