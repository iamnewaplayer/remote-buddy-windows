// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Windows;
using RemoteBuddy.Core.Models;
using RemoteBuddy.Core.Remotes;
using CoreMappingSide = RemoteBuddy.Core.Remotes.RemoteMappingSide;

namespace RemoteBuddy.App.Views.Controls;

public enum RemoteMappingSide
{
    Left,
    Right
}

public sealed record RemoteMappingPlacement(
    RemoteButton Button,
    RemoteMappingSide Side,
    Point Anchor,
    double TargetY);

public static class RemoteMappingLayout
{
    public const double ArrowCardGap = 7;

    public static IReadOnlyList<RemoteMappingPlacement> Gy3lePlacements =>
        GetPlacements(RemoteModelType.GoogleGY3LE);

    public static double GetCanvasHeight(RemoteModelType model) =>
        RemoteCatalog.Get(model).MappingCanvas.CanvasHeight;

    public static Size GetRemoteSize(RemoteModelType model)
    {
        var size = RemoteCatalog.Get(model).MappingCanvas.RemoteSize;
        return new Size(size.Width, size.Height);
    }

    public static IReadOnlyList<RemoteMappingPlacement> GetPlacements(RemoteModelType model) =>
        RemoteCatalog.Get(model).MappingCanvas.ButtonPlacements
            .Select(p => new RemoteMappingPlacement(
                p.Button,
                ToAppSide(p.Side),
                new Point(p.Anchor.X, p.Anchor.Y),
                p.TargetY))
            .ToArray();

    public static (RemoteMappingSide Side, Point Anchor, double TargetY) GetVoicePlacement(RemoteModelType model)
    {
        var voice = RemoteCatalog.Get(model).MappingCanvas.VoicePlacement;
        return (ToAppSide(voice.Side), new Point(voice.Anchor.X, voice.Anchor.Y), voice.TargetY);
    }

    public static string GetIllustrationUri(RemoteModelType model) =>
        "pack://application:,,,/RemoteBuddy.App;component" + RemoteCatalog.Get(model).IllustrationResourcePath;

    private static RemoteMappingSide ToAppSide(CoreMappingSide side) =>
        side == CoreMappingSide.Left ? RemoteMappingSide.Left : RemoteMappingSide.Right;

    public static double GetCardWidth(double canvasWidth, Size remoteSize) =>
        Math.Clamp((canvasWidth - remoteSize.Width - 84) / 2.0, 195, 290);

    public static Point GetRemotePoint(Point anchor, double canvasWidth, double canvasHeight, Size remoteSize)
    {
        double originX = canvasWidth / 2.0 - remoteSize.Width / 2.0;
        double originY = canvasHeight / 2.0 - remoteSize.Height / 2.0;
        return new Point(originX + remoteSize.Width * anchor.X, originY + remoteSize.Height * anchor.Y);
    }

    public static Point GetCardEdgePoint(RemoteMappingSide side, double targetY, double canvasWidth, double canvasHeight, double cardWidth) =>
        new(side == RemoteMappingSide.Left ? cardWidth : canvasWidth - cardWidth, canvasHeight * targetY);

    public static Point GetArrowTip(Point cardEdge, RemoteMappingSide side)
    {
        double dir = side == RemoteMappingSide.Left ? -1 : 1;
        return new Point(cardEdge.X - dir * ArrowCardGap, cardEdge.Y);
    }

    public static (Point Control1, Point Control2) GetControlPoints(Point start, Point end, RemoteMappingSide side)
    {
        double dir = side == RemoteMappingSide.Left ? -1 : 1;
        double distance = Math.Min(70, Math.Max(34, Math.Abs(end.X - start.X) * 0.58));
        double endpointDistance = Math.Min(42, Math.Max(24, distance * 0.6));
        return (
            new Point(start.X + dir * distance, start.Y),
            new Point(end.X - dir * endpointDistance, end.Y));
    }
}
