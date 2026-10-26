using System;
using System.Linq;
using TizenHueSync.Panel;
using Xunit;

namespace TizenHueSync.Core.Tests
{
    public class PanelResponsePickerTests
    {
        private static PanelViewState Ready()
        { return new PanelViewState { Reached = true, Enabled = true, ServiceState = "streaming" }; }

        private static PanelNavigation OpenPicker(PanelViewState state)
        {
            var nav = new PanelNavigation();
            for (int i = 0; nav.HomeFocus != PanelNavigation.Help && i < 10; i++) nav.Handle(PanelKey.Down, state);
            nav.Handle(PanelKey.Accept, state);
            nav.Handle(PanelKey.Right, state); nav.Handle(PanelKey.Right, state);
            nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelPage.Response, nav.Page);
            return nav;
        }

        [Fact]
        public void EveryResponseModeIsOfferedOnceAndFastIsLast()
        {
            Assert.Equal(new[] { ResponseModes.Current, ResponseModes.Direct, ResponseModes.OutputClocked, ResponseModes.Fast },
                PanelNavigation.Responses);
            Assert.All(PanelNavigation.Responses, mode => Assert.True(ResponseModes.IsValid(mode)));
        }

        [Fact]
        public void FocusReachesFastAndStopsThereAndOkSavesIt()
        {
            var state = Ready();
            var nav = OpenPicker(state);
            Assert.Equal(Array.IndexOf(PanelNavigation.Responses, ResponseModes.Default), nav.ResponseFocus);
            for (int i = 0; i < 9; i++) Assert.Equal(PanelActionKind.None, nav.Handle(PanelKey.Down, state).Kind);
            Assert.Equal(PanelNavigation.Responses.Length - 1, nav.ResponseFocus);
            var action = nav.Handle(PanelKey.Accept, state);
            Assert.Equal(PanelActionKind.Response, action.Kind);
            Assert.Equal(ResponseModes.Fast, action.Value);
            Assert.Equal(PanelPage.Home, nav.Page);

            state.Response.ReadStatus(ResponseModes.Fast);
            nav = OpenPicker(state);
            Assert.Equal(3, nav.ResponseFocus); // reopens on the saved mode
            for (int i = 0; i < 9; i++) nav.Handle(PanelKey.Up, state);
            Assert.Equal(0, nav.ResponseFocus);
        }

        [Fact]
        public void EveryResponseRemainsReadableInTheThreeCardWindow()
        {
            var state = Ready(); state.Response.ReadStatus(ResponseModes.Current);
            var nav = OpenPicker(state);
            for (int selected = 0; selected < 4; selected++)
            {
                var scene = PanelScene.Create(nav, state);
                var cards = scene.Elements.Where(e => e.Id.StartsWith("row-") && e.Id.EndsWith("-border") && e.Width == 362).ToArray();
                Assert.Equal(3, cards.Length);
                Assert.All(cards, c => { Assert.Equal(362, c.Width); Assert.True(c.Y + c.Height < 627); });
                Assert.Contains(cards, c => c.Id == "row-" + selected + "-border");
                for (int i = 1; i < cards.Length; i++) Assert.True(cards[i - 1].X + cards[i - 1].Width < cards[i].X);
                Assert.Contains(scene.Elements, e => e.Id == "row-" + selected + "-hint" && e.Height >= 64);
                nav.Handle(PanelKey.Right, state);
            }
            Assert.Contains(PanelScene.Create(nav, state).Elements, e => e.Text == "Experimental");
        }
    }
}
