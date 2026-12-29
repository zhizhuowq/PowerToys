// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Core;

namespace MouseWithoutBorders.UnitTests.Core;

[TestClass]
public sealed class InjectorIpcTests
{
    [TestMethod]
    public void PipeNameIsPerSession()
    {
        Assert.AreEqual("PowerToys.MouseWithoutBorders.v2.Injector.Session.1", InjectorIpc.GetPipeName(1));
        Assert.AreEqual("PowerToys.MouseWithoutBorders.v2.Injector.Session.42", InjectorIpc.GetPipeName(42));
    }

    [TestMethod]
    public void NegativeSessionIsRejected()
    {
        bool threw = false;
        try
        {
            _ = InjectorIpc.GetPipeName(-1);
        }
        catch (ArgumentOutOfRangeException)
        {
            threw = true;
        }

        Assert.IsTrue(threw, "expected ArgumentOutOfRangeException for a negative session id");
    }

    [TestMethod]
    public void MouseRequestRoundTrips()
    {
        var original = InjectorIpcClientRequest.Mouse(0x1234, 0x5678, -120, 0x0800);
        var parsed = InjectorIpcClientRequest.Parse(original.Encode());

        Assert.IsNotNull(parsed);
        Assert.AreEqual("M", parsed.Kind);
        Assert.AreEqual(0x1234, parsed.X);
        Assert.AreEqual(0x5678, parsed.Y);
        Assert.AreEqual(-120, parsed.WheelDelta);
        Assert.AreEqual(0x0800, parsed.Flags);
    }

    [TestMethod]
    public void KeyRequestRoundTrips()
    {
        var original = InjectorIpcClientRequest.Key(0x41, 0x81);
        var parsed = InjectorIpcClientRequest.Parse(original.Encode());

        Assert.IsNotNull(parsed);
        Assert.AreEqual("K", parsed.Kind);
        Assert.AreEqual(0x41, parsed.KeyCode);
        Assert.AreEqual(0x81, parsed.Flags);
    }

    [TestMethod]
    [DataRow("M|1|2|3")]
    [DataRow("M|1|2|3|4|5")]
    [DataRow("K|1")]
    [DataRow("K|abc|2")]
    [DataRow("")]
    [DataRow("?")]
    public void MalformedRequestsAreRejected(string line)
    {
        Assert.IsNull(InjectorIpcClientRequest.Parse(line));
    }

    // FORK PATCH (P1-11): the executor switches on the WM_* event id, not on the SendInput
    // MOUSEEVENTF bitmask, so the mapping has to round-trip. Pinned explicitly: a broken mapping
    // would make every forwarded mouse event fall into the executor's default: return false branch,
    // which is exactly the silent failure this test exists to stop from coming back.
    [TestMethod]
    public void MouseEventFlagsMapToTheSameWmEventIdsSendMouseSwitchesOn()
    {
        Assert.AreEqual(WM.WM_MOUSEMOVE, InputSimulation.MouseFlagsToWmEvent((int)(NativeMethods.MOUSEEVENTF.MOVE | NativeMethods.MOUSEEVENTF.ABSOLUTE)));
        Assert.AreEqual(WM.WM_LBUTTONDOWN, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.LEFTDOWN));
        Assert.AreEqual(WM.WM_LBUTTONUP, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.LEFTUP));
        Assert.AreEqual(WM.WM_RBUTTONDOWN, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.RIGHTDOWN));
        Assert.AreEqual(WM.WM_RBUTTONUP, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.RIGHTUP));
        Assert.AreEqual(WM.WM_MBUTTONDOWN, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.MIDDLEDOWN));
        Assert.AreEqual(WM.WM_MBUTTONUP, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.MIDDLEUP));
        Assert.AreEqual(WM.WM_MOUSEWHEEL, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.WHEEL));
        Assert.AreEqual(WM.WM_MOUSEHWHEEL, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.HWHEEL));
        Assert.AreEqual(WM.WM_XBUTTONDOWN, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.XDOWN));
        Assert.AreEqual(WM.WM_XBUTTONUP, InputSimulation.MouseFlagsToWmEvent((int)NativeMethods.MOUSEEVENTF.XUP));
    }

    [TestMethod]
    public void UnknownMouseFlagsReturnZeroSoTheEventIsSkippedRatherThanMisrouted()
    {
        Assert.AreEqual(0, InputSimulation.MouseFlagsToWmEvent(0));

        // A flag word with no MOVE/button/wheel bit set must not be turned into WM_MOUSEMOVE.
        Assert.AreEqual(0, InputSimulation.MouseFlagsToWmEvent(0x4000)); // VIRTUALDESK only
        Assert.AreEqual(0, InputSimulation.MouseFlagsToWmEvent(0x0001)); // MOVE without ABSOLUTE
    }
}
