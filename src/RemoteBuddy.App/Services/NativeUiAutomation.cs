// Copyright (C) 2026 Remote Buddy Contributors
// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.InteropServices;

namespace RemoteBuddy.App.Services;

[StructLayout(LayoutKind.Sequential)]
internal struct NativePoint
{
    public int X;
    public int Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;

    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

internal static class UiaIds
{
    public const int PropertyBoundingRectangle = 30001;
    public const int PropertyProcessId = 30002;
    public const int PropertyControlType = 30003;
    public const int PropertyName = 30005;
    public const int PropertyHasKeyboardFocus = 30008;
    public const int PropertyIsKeyboardFocusable = 30009;
    public const int PropertyIsEnabled = 30010;
    public const int PropertyAutomationId = 30011;
    public const int PropertyIsPassword = 30019;
    public const int PropertyIsOffscreen = 30022;
    public const int PropertyIsValuePatternAvailable = 30043;
    public const int PropertyValueIsReadOnly = 30046;

    public const int PatternValue = 10002;

    public const int ControlTypeButton = 50000;
    public const int ControlTypeComboBox = 50003;
    public const int ControlTypeEdit = 50004;
    public const int ControlTypeImage = 50006;
    public const int ControlTypeText = 50020;
    public const int ControlTypeCustom = 50025;
    public const int ControlTypeDocument = 50030;
    public const int ControlTypeWindow = 50032;

    public const int TreeScopeElement = 1;
    public const int TreeScopeChildren = 2;
    public const int TreeScopeDescendants = 4;

    public const int AutomationElementModeNone = 0;
    public const int AutomationElementModeFull = 1;
}

[ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
internal class CUIAutomationClass
{
}

[ComImport, Guid("e22ad333-b25f-460c-83d0-0581107395c9")]
internal class CUIAutomation8Class
{
}

[ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCondition
{
}

[ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElementArray
{
    int Length { get; }
    IUIAutomationElement GetElement(int index);
}

[ComImport, Guid("b32a92b5-bc25-4078-9c08-d7ee95c48e03")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationCacheRequest
{
    void AddProperty(int propertyId);
    void AddPattern(int patternId);
    IUIAutomationCacheRequest Clone();
    int TreeScope { get; set; }
    IUIAutomationCondition TreeFilter { get; set; }
    int AutomationElementMode { get; set; }
}

[ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationTreeWalker
{
    IUIAutomationElement? GetParentElement(IUIAutomationElement element);
    IUIAutomationElement? GetFirstChildElement(IUIAutomationElement element);
    IUIAutomationElement? GetLastChildElement(IUIAutomationElement element);
    IUIAutomationElement? GetNextSiblingElement(IUIAutomationElement element);
    IUIAutomationElement? GetPreviousSiblingElement(IUIAutomationElement element);
    IUIAutomationElement? NormalizeElement(IUIAutomationElement element);
    IUIAutomationElement? GetParentElementBuildCache(IUIAutomationElement element, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement? GetFirstChildElementBuildCache(IUIAutomationElement element, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement? GetLastChildElementBuildCache(IUIAutomationElement element, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement? GetNextSiblingElementBuildCache(IUIAutomationElement element, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement? GetPreviousSiblingElementBuildCache(IUIAutomationElement element, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement? NormalizeElementBuildCache(IUIAutomationElement element, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationCondition Condition { get; }
}

[ComImport, Guid("a94cd8b1-0844-4cd6-9d2d-640537ab39e9")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationValuePattern
{
    void SetValue([MarshalAs(UnmanagedType.BStr)] string val);
    string CurrentValue { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CurrentIsReadOnly { get; }
    string CachedValue { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CachedIsReadOnly { get; }
}

[ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomationElement
{
    void SetFocus();
    IntPtr GetRuntimeId();
    IUIAutomationElement? FindFirst(int scope, IUIAutomationCondition condition);
    IUIAutomationElementArray FindAll(int scope, IUIAutomationCondition condition);
    IUIAutomationElement? FindFirstBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElementArray FindAllBuildCache(int scope, IUIAutomationCondition condition, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement BuildUpdatedCache(IUIAutomationCacheRequest cacheRequest);
    [return: MarshalAs(UnmanagedType.Struct)] object? GetCurrentPropertyValue(int propertyId);
    [return: MarshalAs(UnmanagedType.Struct)] object? GetCurrentPropertyValueEx(int propertyId, int ignoreDefaultValue);
    [return: MarshalAs(UnmanagedType.Struct)] object? GetCachedPropertyValue(int propertyId);
    [return: MarshalAs(UnmanagedType.Struct)] object? GetCachedPropertyValueEx(int propertyId, int ignoreDefaultValue);
    IntPtr GetCurrentPatternAs(int patternId, ref Guid riid);
    IntPtr GetCachedPatternAs(int patternId, ref Guid riid);
    [return: MarshalAs(UnmanagedType.IUnknown)] object? GetCurrentPattern(int patternId);
    [return: MarshalAs(UnmanagedType.IUnknown)] object? GetCachedPattern(int patternId);
    IUIAutomationElement? GetCachedParent();
    IUIAutomationElementArray? GetCachedChildren();

    int CurrentProcessId { get; }
    int CurrentControlType { get; }
    string CurrentLocalizedControlType { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CurrentName { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CurrentAcceleratorKey { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CurrentAccessKey { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CurrentHasKeyboardFocus { get; }
    int CurrentIsKeyboardFocusable { get; }
    int CurrentIsEnabled { get; }
    string CurrentAutomationId { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CurrentClassName { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CurrentHelpText { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CurrentCulture { get; }
    int CurrentIsControlElement { get; }
    int CurrentIsContentElement { get; }
    int CurrentIsPassword { get; }
    IntPtr CurrentNativeWindowHandle { get; }
    string CurrentItemType { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CurrentIsOffscreen { get; }
    int CurrentOrientation { get; }
    string CurrentFrameworkId { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CurrentIsRequiredForForm { get; }
    string CurrentItemStatus { [return: MarshalAs(UnmanagedType.BStr)] get; }
    NativeRect CurrentBoundingRectangle { get; }
    IUIAutomationElement? CurrentLabeledBy { get; }
    string CurrentAriaRole { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CurrentAriaProperties { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CurrentIsDataValidForForm { get; }
    IUIAutomationElementArray? CurrentControllerFor { get; }
    IUIAutomationElementArray? CurrentDescribedBy { get; }
    IUIAutomationElementArray? CurrentFlowsTo { get; }
    string CurrentProviderDescription { [return: MarshalAs(UnmanagedType.BStr)] get; }

    int CachedProcessId { get; }
    int CachedControlType { get; }
    string CachedLocalizedControlType { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CachedName { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CachedAcceleratorKey { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CachedAccessKey { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CachedHasKeyboardFocus { get; }
    int CachedIsKeyboardFocusable { get; }
    int CachedIsEnabled { get; }
    string CachedAutomationId { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CachedClassName { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CachedHelpText { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CachedCulture { get; }
    int CachedIsControlElement { get; }
    int CachedIsContentElement { get; }
    int CachedIsPassword { get; }
    IntPtr CachedNativeWindowHandle { get; }
    string CachedItemType { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CachedIsOffscreen { get; }
    int CachedOrientation { get; }
    string CachedFrameworkId { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CachedIsRequiredForForm { get; }
    string CachedItemStatus { [return: MarshalAs(UnmanagedType.BStr)] get; }
    NativeRect CachedBoundingRectangle { get; }
    IUIAutomationElement? CachedLabeledBy { get; }
    string CachedAriaRole { [return: MarshalAs(UnmanagedType.BStr)] get; }
    string CachedAriaProperties { [return: MarshalAs(UnmanagedType.BStr)] get; }
    int CachedIsDataValidForForm { get; }
    IUIAutomationElementArray? CachedControllerFor { get; }
    IUIAutomationElementArray? CachedDescribedBy { get; }
    IUIAutomationElementArray? CachedFlowsTo { get; }
    string CachedProviderDescription { [return: MarshalAs(UnmanagedType.BStr)] get; }

    void GetClickablePoint(out NativePoint clickable, out int gotClickable);
}

[ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation
{
    int CompareElements(IUIAutomationElement el1, IUIAutomationElement el2);
    int CompareRuntimeIds(IntPtr runtimeId1, IntPtr runtimeId2);
    IUIAutomationElement GetRootElement();
    IUIAutomationElement ElementFromHandle(IntPtr hwnd);
    IUIAutomationElement? ElementFromPoint(NativePoint pt);
    IUIAutomationElement? GetFocusedElement();
    IUIAutomationElement GetRootElementBuildCache(IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement ElementFromHandleBuildCache(IntPtr hwnd, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement? ElementFromPointBuildCache(NativePoint pt, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement? GetFocusedElementBuildCache(IUIAutomationCacheRequest cacheRequest);
    IUIAutomationTreeWalker CreateTreeWalker(IUIAutomationCondition pCondition);
    IUIAutomationTreeWalker ControlViewWalker { get; }
    IUIAutomationTreeWalker ContentViewWalker { get; }
    IUIAutomationTreeWalker RawViewWalker { get; }
    IUIAutomationCondition RawViewCondition { get; }
    IUIAutomationCondition ControlViewCondition { get; }
    IUIAutomationCondition ContentViewCondition { get; }
    IUIAutomationCacheRequest CreateCacheRequest();
    IUIAutomationCondition CreateTrueCondition();
    IUIAutomationCondition CreateFalseCondition();
    IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
    IUIAutomationCondition CreatePropertyConditionEx(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value, int flags);
    IUIAutomationCondition CreateAndCondition(IUIAutomationCondition condition1, IUIAutomationCondition condition2);
    IUIAutomationCondition CreateAndConditionFromArray([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] IUIAutomationCondition[] conditions);
    IUIAutomationCondition CreateAndConditionFromNativeArray(IntPtr conditions, int conditionCount);
    IUIAutomationCondition CreateOrCondition(IUIAutomationCondition condition1, IUIAutomationCondition condition2);
    IUIAutomationCondition CreateOrConditionFromArray([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] IUIAutomationCondition[] conditions);
    IUIAutomationCondition CreateOrConditionFromNativeArray(IntPtr conditions, int conditionCount);
    IUIAutomationCondition CreateNotCondition(IUIAutomationCondition condition);
    void AddAutomationEventHandler(int eventId, IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void RemoveAutomationEventHandler(int eventId, IUIAutomationElement element, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void AddPropertyChangedEventHandlerNativeArray(IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler, IntPtr propertyArray, int propertyCount);
    void AddPropertyChangedEventHandler(IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler, IntPtr propertyArray);
    void RemovePropertyChangedEventHandler(IUIAutomationElement element, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void AddStructureChangedEventHandler(IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void RemoveStructureChangedEventHandler(IUIAutomationElement element, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void AddFocusChangedEventHandler(IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void RemoveFocusChangedEventHandler([MarshalAs(UnmanagedType.IUnknown)] object handler);
    void RemoveAllEventHandlers();
    void IntNativeArrayToSafeArray(IntPtr array, int arrayCount, out IntPtr safeArray);
    void IntSafeArrayToNativeArray(IntPtr intArray, out IntPtr array, out int arrayCount);
    [return: MarshalAs(UnmanagedType.Struct)] object RectToVariant(NativeRect rc);
    NativeRect VariantToRect([MarshalAs(UnmanagedType.Struct)] object var);
    void SafeArrayToRectNativeArray(IntPtr rects, out IntPtr rectArray, out int rectArrayCount);
    [return: MarshalAs(UnmanagedType.IUnknown)] object CreateProxyFactoryEntry([MarshalAs(UnmanagedType.IUnknown)] object factory);
    object ProxyFactoryMapping { [return: MarshalAs(UnmanagedType.IUnknown)] get; }
    [return: MarshalAs(UnmanagedType.BStr)] string GetPropertyProgrammaticName(int property);
    [return: MarshalAs(UnmanagedType.BStr)] string GetPatternProgrammaticName(int pattern);
    void PollForPotentialSupportedPatterns(IUIAutomationElement pElement, out IntPtr patternIds, out IntPtr patternNames);
    void PollForPotentialSupportedProperties(IUIAutomationElement pElement, out IntPtr propertyIds, out IntPtr propertyNames);
    int CheckNotSupported([MarshalAs(UnmanagedType.Struct)] object value);
    object ReservedNotSupportedValue { [return: MarshalAs(UnmanagedType.IUnknown)] get; }
    object ReservedMixedAttributeValue { [return: MarshalAs(UnmanagedType.IUnknown)] get; }
    IUIAutomationElement? ElementFromIAccessible([MarshalAs(UnmanagedType.IUnknown)] object accessible, int childId);
    IUIAutomationElement? ElementFromIAccessibleBuildCache([MarshalAs(UnmanagedType.IUnknown)] object accessible, int childId, IUIAutomationCacheRequest cacheRequest);
}

[ComImport, Guid("34723aff-0c9d-49d0-9896-7ab52df8cd8a")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IUIAutomation2
{
    // IUIAutomation vtable slots [00..54]
    int CompareElements(IUIAutomationElement el1, IUIAutomationElement el2);
    int CompareRuntimeIds(IntPtr runtimeId1, IntPtr runtimeId2);
    IUIAutomationElement GetRootElement();
    IUIAutomationElement ElementFromHandle(IntPtr hwnd);
    IUIAutomationElement? ElementFromPoint(NativePoint pt);
    IUIAutomationElement? GetFocusedElement();
    IUIAutomationElement GetRootElementBuildCache(IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement ElementFromHandleBuildCache(IntPtr hwnd, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement? ElementFromPointBuildCache(NativePoint pt, IUIAutomationCacheRequest cacheRequest);
    IUIAutomationElement? GetFocusedElementBuildCache(IUIAutomationCacheRequest cacheRequest);
    IUIAutomationTreeWalker CreateTreeWalker(IUIAutomationCondition pCondition);
    IUIAutomationTreeWalker ControlViewWalker { get; }
    IUIAutomationTreeWalker ContentViewWalker { get; }
    IUIAutomationTreeWalker RawViewWalker { get; }
    IUIAutomationCondition RawViewCondition { get; }
    IUIAutomationCondition ControlViewCondition { get; }
    IUIAutomationCondition ContentViewCondition { get; }
    IUIAutomationCacheRequest CreateCacheRequest();
    IUIAutomationCondition CreateTrueCondition();
    IUIAutomationCondition CreateFalseCondition();
    IUIAutomationCondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
    IUIAutomationCondition CreatePropertyConditionEx(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value, int flags);
    IUIAutomationCondition CreateAndCondition(IUIAutomationCondition condition1, IUIAutomationCondition condition2);
    IUIAutomationCondition CreateAndConditionFromArray([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] IUIAutomationCondition[] conditions);
    IUIAutomationCondition CreateAndConditionFromNativeArray(IntPtr conditions, int conditionCount);
    IUIAutomationCondition CreateOrCondition(IUIAutomationCondition condition1, IUIAutomationCondition condition2);
    IUIAutomationCondition CreateOrConditionFromArray([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_UNKNOWN)] IUIAutomationCondition[] conditions);
    IUIAutomationCondition CreateOrConditionFromNativeArray(IntPtr conditions, int conditionCount);
    IUIAutomationCondition CreateNotCondition(IUIAutomationCondition condition);
    void AddAutomationEventHandler(int eventId, IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void RemoveAutomationEventHandler(int eventId, IUIAutomationElement element, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void AddPropertyChangedEventHandlerNativeArray(IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler, IntPtr propertyArray, int propertyCount);
    void AddPropertyChangedEventHandler(IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler, IntPtr propertyArray);
    void RemovePropertyChangedEventHandler(IUIAutomationElement element, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void AddStructureChangedEventHandler(IUIAutomationElement element, int scope, IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void RemoveStructureChangedEventHandler(IUIAutomationElement element, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void AddFocusChangedEventHandler(IUIAutomationCacheRequest? cacheRequest, [MarshalAs(UnmanagedType.IUnknown)] object handler);
    void RemoveFocusChangedEventHandler([MarshalAs(UnmanagedType.IUnknown)] object handler);
    void RemoveAllEventHandlers();
    void IntNativeArrayToSafeArray(IntPtr array, int arrayCount, out IntPtr safeArray);
    void IntSafeArrayToNativeArray(IntPtr intArray, out IntPtr array, out int arrayCount);
    [return: MarshalAs(UnmanagedType.Struct)] object RectToVariant(NativeRect rc);
    NativeRect VariantToRect([MarshalAs(UnmanagedType.Struct)] object var);
    void SafeArrayToRectNativeArray(IntPtr rects, out IntPtr rectArray, out int rectArrayCount);
    [return: MarshalAs(UnmanagedType.IUnknown)] object CreateProxyFactoryEntry([MarshalAs(UnmanagedType.IUnknown)] object factory);
    object ProxyFactoryMapping { [return: MarshalAs(UnmanagedType.IUnknown)] get; }
    [return: MarshalAs(UnmanagedType.BStr)] string GetPropertyProgrammaticName(int property);
    [return: MarshalAs(UnmanagedType.BStr)] string GetPatternProgrammaticName(int pattern);
    void PollForPotentialSupportedPatterns(IUIAutomationElement pElement, out IntPtr patternIds, out IntPtr patternNames);
    void PollForPotentialSupportedProperties(IUIAutomationElement pElement, out IntPtr propertyIds, out IntPtr propertyNames);
    int CheckNotSupported([MarshalAs(UnmanagedType.Struct)] object value);
    object ReservedNotSupportedValue { [return: MarshalAs(UnmanagedType.IUnknown)] get; }
    object ReservedMixedAttributeValue { [return: MarshalAs(UnmanagedType.IUnknown)] get; }
    IUIAutomationElement? ElementFromIAccessible([MarshalAs(UnmanagedType.IUnknown)] object accessible, int childId);
    IUIAutomationElement? ElementFromIAccessibleBuildCache([MarshalAs(UnmanagedType.IUnknown)] object accessible, int childId, IUIAutomationCacheRequest cacheRequest);

    // IUIAutomation2 vtable slots [55..60]
    int AutoSetFocus { get; set; }
    uint ConnectionTimeout { get; set; }
    uint TransactionTimeout { get; set; }
}

/// <summary>
/// Creates native COM UI Automation (UIA3) instances directly against UIAutomationCore.dll,
/// avoiding the slow WPF UIA2 bridge on modern Chromium/Electron applications.
/// </summary>
internal static class NativeUiAutomation
{
    public static IUIAutomation Create(uint connectionTimeoutMs = 200, uint transactionTimeoutMs = 350)
    {
        try
        {
            var uia2 = (IUIAutomation2)new CUIAutomation8Class();
            uia2.ConnectionTimeout = connectionTimeoutMs;
            uia2.TransactionTimeout = transactionTimeoutMs;
            return (IUIAutomation)uia2;
        }
        catch (COMException)
        {
            return (IUIAutomation)new CUIAutomationClass();
        }
    }
}
