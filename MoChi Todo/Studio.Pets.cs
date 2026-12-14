using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace MoChiTodo;

public partial class MainWindow
{
    private PetPlayer? petPlayer;
    private TextBlock? petBadge;
    private PetPackage? shownPet;
    private int petGeneration;

    private void AddPetMenu()
    {
        var menu = new MenuItem { Header = "桌宠" };
        ViewMenu.Items.Add(menu);
        ViewMenu.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != ViewMenu) return;
            menu.Items.Clear();
            AddMenuAction(menu, pet == null ? "显示桌宠" : "收起桌宠", TogglePet);
            menu.Items.Add(new Separator());
            AddPetChoices(menu);
            menu.Items.Add(new Separator());
            AddMenuAction(menu, "桌宠画廊与设置…", () => PetGallery());
        };
    }

    private void AddPetChoices(ItemsControl items)
    {
        var choices = PetPackage.Discover();
        string id = shownPet?.Id ?? PetPackage.Selected(choices, Studio).Id;
        foreach (var choice in choices)
        {
            var item = new MenuItem { Header = choice.Name, IsCheckable = true, IsChecked = choice.Id == id };
            item.Click += (_, _) => SelectPet(choice);
            items.Items.Add(item);
        }
    }

    private void SelectPet(PetPackage choice)
    {
        SaveStudio(s => { s.PetId = choice.Id; s.Pet = true; });
        if (pet == null) ShowPet();
        else ApplyPet(choice);
    }

    private void TogglePet()
    {
        if (pet != null)
        {
            SaveStudio(s => s.Pet = false);
            pet.Close();
            return;
        }
        SelectPet(PetPackage.Selected(PetPackage.Discover(), Studio));
    }

    private void ShowPet()
    {
        if (pet != null) return;
        // Keep the original placement key when switching characters.
        var win = pet = Floating("糯米团子", 116, 128);
        var menu = new ContextMenu();
        win.ContextMenu = menu;
        win.ContextMenuOpening += (_, _) =>
        {
            menu.Items.Clear();
            var switcher = new MenuItem { Header = "切换桌宠" };
            AddPetChoices(switcher);
            menu.Items.Add(switcher);
            if (petPlayer != null)
            {
                var play = new MenuItem { Header = "播放动作" };
                foreach (var (motion, label) in new[]{
                    (PetMotion.Idle,"待机"), (PetMotion.Right,"向右跑"),(PetMotion.Left,"向左跑"),
                    (PetMotion.Wave,"挥手"),(PetMotion.Jump,"跳跃"),(PetMotion.Failed,"沮丧"),
                    (PetMotion.Waiting,"等待"),(PetMotion.Working,"忙碌"),(PetMotion.Review,"专注")})
                    AddMenuAction(play, label, () => petPlayer?.Gesture(motion));
                menu.Items.Add(play);
            }
            menu.Items.Add(new Separator());
            AddMenuAction(menu, "专注…", () => StartFocus(null));
            AddMenuAction(menu, "桌宠画廊与设置…", () => PetGallery());
            AddMenuAction(menu, "收起桌宠", TogglePet);
        };
        win.MouseEnter += (_, _) =>
        {
            lastActive = DateTime.Now;
            if (Studio.PetReacts && Studio.Motion!=0 && Mouse.LeftButton == MouseButtonState.Released) petPlayer?.Gesture(PetMotion.Wave);
        };
        var prev = win.Left;
        win.LocationChanged += (_, _) =>
        {
            double dx = win.Left - prev;
            prev = win.Left;
            if (Studio.PetReacts && Studio.Motion!=0 && Mouse.LeftButton == MouseButtonState.Pressed && Math.Abs(dx) > .3)
                petPlayer?.Gesture(dx > 0 ? PetMotion.Right : PetMotion.Left);
        };
        win.Closed += (_, _) =>
        {
            petGeneration++; CloseCompanions();
            petPlayer?.Dispose(); petPlayer = null; petBadge = null; shownPet = null; pet = null;
            if (!exitRequested && !importing && Studio.Pet) SaveStudio(s => s.Pet = false);
        };
        ApplyPet(PetPackage.Selected(PetPackage.Discover(), Studio));
        WirePet(win); win.Show(); ApplyPetStyle(win);
        if(presenting || suspended || (Studio.PetHide && Fullscreen())){petHidden=true;win.Hide();}
    }

    private async void ApplyPet(PetPackage choice)
    {
        if (pet is not { } win) return;
        int generation = ++petGeneration;
        PetArtwork? artwork = null;
        string? error = null;
        if (choice.HasArtwork)
        {
            try { artwork = await Task.Run(choice.LoadArtwork); }
            catch (Exception ex) { error = choice.Name + " 无法载入，已显示糯米团子。\n" + ex.Message; choice = PetPackage.Mochi; }
        }
        if (generation != petGeneration || pet != win) return;
        petPlayer?.Dispose(); petPlayer = null; petBadge = null;
        win.BeginAnimation(Window.LeftProperty, null);
        shownPet = choice;
        win.Title = choice.Name;
        win.ToolTip = error;
        win.Content = null;
        petStatus = "";
        if (artwork != null)
        {
            var avatar = new Image { Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Bottom, Height = 122 * Studio.PetSize / 100d };
            petBadge = Line("", 12);
            petBadge.TextAlignment = TextAlignment.Center;
            var badge = new Border
            {
                Child = petBadge,
                Background = Brush("#FFF9FC"),
                CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Visibility = Visibility.Collapsed
            };
            var root = new Grid();
            root.Children.Add(avatar); root.Children.Add(badge);
            win.Content = root;
            petPlayer = artwork.Attach(avatar);
            if(Studio.Motion!=0)petPlayer?.Gesture(PetMotion.Wave);
        }
        DrawPet();
        ApplyPetStyle(win); PopulateCompanions();
        if (error != null && IsVisible) MessageBox.Show(this, error, "桌宠");
    }

    private void UpdatePetStatus(string state)
    {
        if (petBadge == null) return;
        petPlayer?.SetLoop(resting || (focusTarget != null && !clock.IsRunning) || state == "z Z" ? PetMotion.Waiting :
            focusTarget != null ? PetMotion.Review : PetMotion.Idle);
        if (bubbleUntil > DateTime.Now) state = bubbleText;
        if (petBadge.Text == state && state.Length > 0) return;
        petBadge.Text = state;
        ((Border)petBadge.Parent).Visibility = state.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
