Imports System
Imports ZwSoft.ZwCAD.ApplicationServices
Imports ZwSoft.ZwCAD.DatabaseServices
Imports ZwSoft.ZwCAD.EditorInput
Imports ZwSoft.ZwCAD.Geometry

''' <summary>视图视野相关公共函数。</summary>
Public Module ViewHelper

    ''' <summary>
    ''' 把视野缩放到给定 WCS 范围，自动加 20% 边距并修正视口宽高比；用标准 WCS→DCS 变换（含视图旋转/视点），
    ''' 平面视图与带扭转视图下都正确。onlyIfOutside=True 时范围完全在当前视野内（留 5% 余量）则不动视野；
    ''' onlyIfOutside=False 时总是把范围居中显示。
    ''' </summary>
    Public Sub ZoomToExtents(ed As Editor, ext As Extents3d, Optional onlyIfOutside As Boolean = False)
        If ed Is Nothing Then Return
        Dim vtr As ViewTableRecord = ed.GetCurrentView()
        If vtr Is Nothing OrElse vtr.Height <= 1.0E-9 OrElse vtr.Width <= 1.0E-9 Then Return
        ' WCS → DCS：先按视图方向立平面，再叠加视点位移与视图旋转
        Dim extDc As Extents3d = ext
        extDc.TransformBy(Matrix3d.PlaneToWorld(New Plane(Point3d.Origin, vtr.ViewDirection)))
        extDc.TransformBy(Matrix3d.Displacement(vtr.Target - Point3d.Origin) *
                          Matrix3d.Rotation(vtr.ViewTwist, vtr.ViewDirection, Point3d.Origin))

        Dim hw As Double = vtr.Width / 2.0, hh As Double = vtr.Height / 2.0
        Dim cx As Double = vtr.CenterPoint.X, cy As Double = vtr.CenterPoint.Y
        If onlyIfOutside AndAlso
           extDc.MinPoint.X >= cx - hw * 0.95 AndAlso extDc.MaxPoint.X <= cx + hw * 0.95 AndAlso
           extDc.MinPoint.Y >= cy - hh * 0.95 AndAlso extDc.MaxPoint.Y <= cy + hh * 0.95 Then Return

        Dim w As Double = extDc.MaxPoint.X - extDc.MinPoint.X
        Dim h As Double = extDc.MaxPoint.Y - extDc.MinPoint.Y
        If w < 1.0E-9 Then w = 1.0
        If h < 1.0E-9 Then h = 1.0
        Dim ar As Double = vtr.Width / vtr.Height
        vtr.CenterPoint = New Point2d((extDc.MinPoint.X + extDc.MaxPoint.X) / 2.0,
                                      (extDc.MinPoint.Y + extDc.MaxPoint.Y) / 2.0)
        vtr.Width = Math.Max(w, h * ar) * 1.2
        vtr.Height = Math.Max(h, w / ar) * 1.2
        ed.SetCurrentView(vtr)
    End Sub

End Module