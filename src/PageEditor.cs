using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MusicBar
{
    // The server hands out an independent draft. Nothing is published until
    // SaveDashboard accepts the revision that was originally opened here.
    internal sealed class PageEditor : Window
    {
        private sealed class Widget
        {
            public readonly string Id, Title, Short;
            public readonly Brush Color;
            public readonly Geometry Icon;
            public Widget(string id, string title, string compact, string color, string icon)
            {
                Id=id; Title=title; Short=compact;
                Color=Paint(color);
                Icon=Geometry.Parse(icon);
                Icon.Freeze();
            }
        }

        private static readonly Widget[] Catalog = {
            new Widget("player","Плеер","Плеер","#FFCF24","M2,8 V12 M6,5 V15 M10,2 V18 M14,5 V15 M18,8 V12"),
            new Widget("cpu","Процессор","Процессор","#67DFBE","M4,4 H16 V16 H4 Z M7,7 H13 V13 H7 Z M7,2 V4 M13,2 V4 M7,16 V18 M13,16 V18 M2,7 H4 M2,13 H4 M16,7 H18 M16,13 H18"),
            new Widget("gpu","Видеокарта и температура","Видеокарта","#AC9AFF","M2,3 V17 M2,5 H18 V15 H2 M5,8 H7 M5,11 H7 M10,10 A3,3 0 1 1 16,10 A3,3 0 1 1 10,10"),
            new Widget("memory","ОЗУ и видеопамять","Память","#7CC6FF","M2,5 H18 V14 H2 Z M5,8 V11 M10,8 V11 M15,8 V11 M5,14 V16 M10,14 V16 M15,14 V16"),
            new Widget("clock","Часы и дата","Часы и дата","#7CC6FF","M2,10 A8,8 0 1 1 18,10 A8,8 0 1 1 2,10 M10,5 V10 L13,12"),
            new Widget("track","Трек и лайк","Трек и лайк","#FF91A9","M10,17 L3,10 C-1,4 6,0 10,6 C14,0 21,4 17,10 Z"),
            new Widget("controls","Кнопки плеера","Кнопки","#FFCF24","M4,5 V15 M8,4 L16,10 L8,16 Z"),
            new Widget("volume","Громкость","Громкость","#67DFBE","M2,7 H6 L10,3 V17 L6,13 H2 Z M13,7 Q16,10 13,13 M16,4 Q21,10 16,16"),
            new Widget("temp","Температура видеокарты","Темп. GPU","#FF9C78","M8,11 V4 A2,2 0 0 1 12,4 V11 A4,4 0 1 1 8,11 M10,9 V15 M15,5 H17 M15,8 H16"),
            new Widget("cover","Обложка","Обложка","#D6A8FF","M2,2 H18 V18 H2 Z M5,10 A5,5 0 1 1 15,10 A5,5 0 1 1 5,10 M10,9 V11")
        };
        private const int PageLimit=12;
        private readonly DockServer server;
        private DashboardLayout draft;
        private readonly Grid root, preview;
        private readonly ListBox pages, widgets;
        private readonly TextBox name;
        private readonly TextBlock status;
        private readonly Button[] choices;
        private bool updating;

        private static Brush Paint(string hex)
        {
            var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        internal PageEditor(Window owner, DockServer server)
        {
            this.server=server;
            Owner=owner;
            Title="Страницы телефона";
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            ShowInTaskbar=false;
            Background=Paint("#111217");
            Foreground=Paint("#F6F7FA");
            FontFamily=new FontFamily("Segoe UI");
            FontSize=14;
            UseLayoutRounding=true;
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
            Size area=SystemParameters.WorkArea.Size;
            var source=owner==null ? null : PresentationSource.FromVisual(owner) as System.Windows.Interop.HwndSource;
            if(source!=null && source.CompositionTarget!=null)
            {
                var screen=System.Windows.Forms.Screen.FromHandle(source.Handle).WorkingArea;
                var size=source.CompositionTarget.TransformFromDevice.Transform(new Vector(screen.Width,screen.Height));
                area=new Size(size.X,size.Y);
            }
            Width=Math.Min(974,area.Width-16);
            Height=Math.Min(668,area.Height-16);
            MinWidth=Math.Min(838,Width);
            MinHeight=Math.Min(545,Height);
            root=(Grid)XamlReader.Parse(Markup);
            Content=root;
            root.SizeChanged+=delegate {
                bool compact=root.ActualHeight<510;
                Find<TextBlock>("Introduction").Visibility=compact ? Visibility.Collapsed : Visibility.Visible;
                root.RowDefinitions[0].Height=new GridLength(compact?40:65);
                root.RowDefinitions[2].Height=new GridLength(compact?54:62);
            };
            preview=Find<Grid>("Preview");
            pages=Find<ListBox>("Pages");
            widgets=Find<ListBox>("Widgets");
            name=Find<TextBox>("PageName");
            status=Find<TextBlock>("Status");
            var palette=Find<Panel>("Palette");
            choices=Catalog.Select(w=>{
                var button=new Button { Tag=w.Id, ToolTip=w.Title, Height=Double.NaN, Margin=new Thickness(3) };
                button.Click+=delegate { AddWidget(w); };
                palette.Children.Add(button);
                return button;
            }).ToArray();
            pages.SelectionChanged+=delegate { if(!updating && Current!=null) LoadPage(0); };
            widgets.SelectionChanged+=delegate { if(!updating) UpdateWidgets(); };
            foreach(var list in new[]{pages,widgets})
            {
                list.PreviewKeyDown+=ListKeys;
                list.SizeChanged+=delegate {
                    if(list.SelectedItem!=null)list.ScrollIntoView(list.SelectedItem);
                };
            }
            name.TextChanged+=delegate {
                if(updating || Current==null)return;
                Current.name=name.Text;
                UpdatePageRow();
            };
            Find<Button>("NewPage").Click+=delegate { AddPage(); };
            Find<Button>("PageUp").Click+=delegate { MoveItem(true,-1); };
            Find<Button>("PageDown").Click+=delegate { MoveItem(true,1); };
            Find<Button>("DeletePage").Click+=delegate { RemoveItem(true); };
            Find<Button>("WidgetUp").Click+=delegate { MoveItem(false,-1); };
            Find<Button>("WidgetDown").Click+=delegate { MoveItem(false,1); };
            Find<Button>("DeleteWidget").Click+=delegate { RemoveItem(false); };
            Find<Button>("Save").Click+=delegate { Save(); };
            Find<Button>("Reload").Click+=delegate { Reload(); };
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.S && Keyboard.Modifiers==ModifierKeys.Control){ e.Handled=true; Save(); }
            };
            Reload();
        }

        private T Find<T>(string id) where T:class { return (T)root.FindName(id); }
        private DashboardPage Current { get {return pages.SelectedIndex<0 ? null : draft.pages[pages.SelectedIndex];} }
        private void Reload()
        {
            draft=server.GetDashboard();
            Find<Button>("Reload").Visibility=Visibility.Collapsed;
            Find<Button>("Save").IsEnabled=true;
            ShowPages(0);
        }

        private void Hint(string error=null)
        {
            if(!Find<Button>("Save").IsEnabled)return;
            status.Text=error ?? "Сохранённые страницы появятся в приложении MusicBar на телефоне.";
            status.Foreground=Paint(error==null?"#ADB3C3":"#FFD775");
        }

        private void ListKeys(object sender, KeyEventArgs e)
        {
            bool isPage=sender==pages;
            var list=(ListBox)sender;
            if(e.Key==Key.Delete && Keyboard.Modifiers==ModifierKeys.None) RemoveItem(isPage);
            else if(Keyboard.Modifiers==ModifierKeys.Control && (e.Key==Key.Up || e.Key==Key.Down))
                MoveItem(isPage,e.Key==Key.Up ? -1 : 1);
            else return;
            e.Handled=true;
            if(list.SelectedItem!=null)((ListBoxItem)list.SelectedItem).Focus();
        }

        private void AddPage()
        {
            if(draft.pages.Count>=PageLimit)return;
            int n=draft.pages.Count+1;
            while(draft.pages.Any(p=>p.name.Trim()=="Страница "+n))++n;
            draft.pages.Add(new DashboardPage{name="Страница "+n,widgets=new List<string>()});
            ShowPages(draft.pages.Count-1);
            name.Focus();
            name.SelectAll();
        }

        private void AddWidget(Widget widget)
        {
            if(Current==null || Current.widgets.Contains(widget.Id))return;
            Current.widgets.Add(widget.Id);
            LoadPage(Current.widgets.Count-1);
        }

        private void MoveItem(bool page,int delta)
        {
            int i=page ? pages.SelectedIndex : widgets.SelectedIndex;
            int to=i+delta;
            if(i<0 || to<0 || to>=(page?draft.pages.Count:Current.widgets.Count))return;
            if(page)
            {
                var item=Current;
                draft.pages.RemoveAt(i);
                draft.pages.Insert(to,item);
                ShowPages(to);
            }
            else
            {
                var ids=Current.widgets;
                string item=ids[i];
                ids.RemoveAt(i);
                ids.Insert(to,item);
                LoadPage(to);
            }
        }

        private void RemoveItem(bool page)
        {
            int i=page ? pages.SelectedIndex : widgets.SelectedIndex;
            if(i<0)return;
            if(page)
            {
                if(draft.pages.Count<=1)return;
                draft.pages.RemoveAt(i);
                ShowPages(Math.Min(i,draft.pages.Count-1));
            }
            else
            {
                Current.widgets.RemoveAt(i);
                LoadPage(Math.Min(i,Current.widgets.Count-1));
            }
        }

        private static ListBoxItem Row(UIElement mark,string label)
        {
            var caption=new TextBlock { Text=label, VerticalAlignment=VerticalAlignment.Center,
                TextTrimming=TextTrimming.CharacterEllipsis, Margin=new Thickness(10,0,0,0) };
            var content=new DockPanel();
            content.Children.Add(mark);
            content.Children.Add(caption);
            var item=new ListBoxItem { Content=content, Tag=caption, ToolTip=label };
            AutomationProperties.SetName(item,label);
            return item;
        }

        private void ShowPages(int selected)
        {
            updating=true;
            pages.Items.Clear();
            for(int i=0;i<draft.pages.Count;++i)
            {
                var number=new TextBlock { Text=(i+1).ToString("00"), FontSize=12, Foreground=Paint("#ADB3C3"),
                    VerticalAlignment=VerticalAlignment.Center };
                pages.Items.Add(Row(number,PageTitle(draft.pages[i])));
            }
            pages.SelectedIndex=selected;
            pages.ScrollIntoView(pages.SelectedItem);
            Find<TextBlock>("PageCount").Text=draft.pages.Count+" / "+PageLimit;
            Find<Button>("NewPage").IsEnabled=draft.pages.Count<PageLimit;
            Find<Button>("DeletePage").IsEnabled=draft.pages.Count>1;
            LoadPage(0);
        }

        private static string PageTitle(DashboardPage page)
        {
            return String.IsNullOrWhiteSpace(page.name) ? "Без названия" : page.name.Trim();
        }

        private void UpdatePageRow()
        {
            var row=(ListBoxItem)pages.SelectedItem;
            string title=PageTitle(Current);
            ((TextBlock)row.Tag).Text=title;
            row.ToolTip=title;
            AutomationProperties.SetName(row,title);
            Find<TextBlock>("NameCount").Text=Current.name.Length+" / 24";
            Hint(ValidName(Current.name) ? null : "Введите название страницы без управляющих символов.");
        }

        private void LoadPage(int selectedWidget)
        {
            updating=true;
            var page=Current;
            Find<Button>("PageUp").IsEnabled=pages.SelectedIndex>0;
            Find<Button>("PageDown").IsEnabled=pages.SelectedIndex<draft.pages.Count-1;
            name.Text=page.name;
            UpdatePageRow();
            widgets.Items.Clear();
            foreach(string id in page.widgets)
            {
                var w=Catalog.First(x=>x.Id==id);
                var icon=new Path { Data=w.Icon, Stroke=w.Color, StrokeThickness=1.65,
                    StrokeLineJoin=PenLineJoin.Round, StrokeStartLineCap=PenLineCap.Round, StrokeEndLineCap=PenLineCap.Round,
                    Width=20, Height=20, VerticalAlignment=VerticalAlignment.Center };
                widgets.Items.Add(Row(icon,w.Title));
            }
            if(widgets.Items.Count>0)
            {
                widgets.SelectedIndex=selectedWidget;
                widgets.ScrollIntoView(widgets.SelectedItem);
            }
            for(int i=0;i<Catalog.Length;++i)
            {
                var w=Catalog[i];
                bool added=page.widgets.Contains(w.Id);
                choices[i].IsEnabled=!added;
                choices[i].Content=(added?"✓  ":"+  ")+w.Short;
                AutomationProperties.SetName(choices[i],(added?"Добавлено. ":"Добавить виджет. ")+w.Title);
            }
            Find<TextBlock>("WidgetCount").Text=page.widgets.Count+" / "+Catalog.Length;
            Find<TextBlock>("NoWidgets").Visibility=page.widgets.Count==0 ? Visibility.Visible : Visibility.Collapsed;
            updating=false;
            UpdateWidgets();
        }

        private void UpdateWidgets()
        {
            int index=widgets.SelectedIndex;
            Find<Button>("WidgetUp").IsEnabled=index>0;
            Find<Button>("WidgetDown").IsEnabled=index>=0 && index<widgets.Items.Count-1;
            Find<Button>("DeleteWidget").IsEnabled=index>=0;
            DrawPreview();
        }

        // Same reading order and wide-player rule as splitWidgets on Android.
        private static int Split(List<string> ids)
        {
            int n=ids.Count;
            if(n<=1)return n;
            if(n<=4 && ids[0]=="player")return 1;
            if(n<=4 && ids[n-1]=="player")return n-1;
            int split=(n+1)/2;
            if(n%2==1 && ids.Take(split).Contains("player"))--split;
            return split;
        }

        private void DrawPreview()
        {
            preview.Children.Clear();
            preview.ColumnDefinitions.Clear();
            var ids=Current.widgets;
            int split=Split(ids);
            for(int col=0;col<(ids.Count>1?2:1);++col)
            {
                preview.ColumnDefinitions.Add(new ColumnDefinition());
                var stack=new Grid();
                Grid.SetColumn(stack,col);
                preview.Children.Add(stack);
                for(int i=col==0?0:split;i<(col==0?split:ids.Count);++i)
                {
                    var w=Catalog.First(x=>x.Id==ids[i]);
                    int row=stack.RowDefinitions.Count;
                    stack.RowDefinitions.Add(new RowDefinition { MinHeight=20, Height=new GridLength(w.Id=="player"?2.4:1,GridUnitType.Star) });
                    var tile=new Border { Background=Paint("#24262F"), CornerRadius=new CornerRadius(5),
                        BorderBrush=widgets.SelectedIndex==i?Paint("#FFCF24"):Brushes.Transparent,
                        BorderThickness=new Thickness(1), Margin=new Thickness(2), ClipToBounds=true };
                    tile.Child=new TextBlock { Text=w.Short, Foreground=w.Color, FontSize=11,
                        TextTrimming=TextTrimming.CharacterEllipsis, VerticalAlignment=VerticalAlignment.Center,
                        HorizontalAlignment=HorizontalAlignment.Center };
                    Grid.SetRow(tile,row);
                    stack.Children.Add(tile);
                }
            }
        }

        private static bool ValidName(string text)
        {
            return text.Trim().Length>0 && text.Trim().Length<=24 && !text.Any(Char.IsControl);
        }

        private void Save()
        {
            if(!Find<Button>("Save").IsEnabled)return;
            for(int i=0;i<draft.pages.Count;++i)
            {
                var p=draft.pages[i];
                if(!ValidName(p.name))
                {
                    ShowPages(i);
                    name.Focus();
                    name.SelectAll();
                    return;
                }
                if(p.widgets.Count==0)
                {
                    ShowPages(i);
                    Hint("Добавьте на страницу хотя бы один виджет.");
                    choices[0].Focus();
                    return;
                }
            }
            var copy=new DashboardLayout { version=draft.version, revision=draft.revision,
                pages=draft.pages.Select(p=>new DashboardPage {name=p.name.Trim(),widgets=new List<string>(p.widgets)}).ToList() };
            int result=server.SaveDashboard(copy);
            if(result>0) { DialogResult=true; return; }
            if(result==-1)
            {
                Hint("Страницы изменились. При загрузке несохранённые правки пропадут.");
                Find<Button>("Save").IsEnabled=false;
                Find<Button>("Reload").Visibility=Visibility.Visible;
            }
            else Hint(result==-2 ? "Проверьте названия страниц и наборы виджетов." :
                "Не удалось записать настройки на ПК. Попробуйте ещё раз.");
        }

        private const string Markup=@"<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
              xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Margin='20,14'>
          <Grid.Resources>
            <Style TargetType='Border' x:Key='Card'>
              <Setter Property='Background' Value='#1B1C23'/><Setter Property='CornerRadius' Value='13'/>
              <Setter Property='Padding' Value='13'/>
            </Style>
            <Style TargetType='TextBlock' x:Key='Heading'>
              <Setter Property='FontWeight' Value='SemiBold'/><Setter Property='FontSize' Value='16'/>
              <Setter Property='VerticalAlignment' Value='Center'/>
            </Style>
            <Style TargetType='TextBlock' x:Key='Counter'>
              <Setter Property='FontSize' Value='12'/><Setter Property='Foreground' Value='#ADB3C3'/>
              <Setter Property='HorizontalAlignment' Value='Right'/><Setter Property='VerticalAlignment' Value='Center'/>
            </Style>
            <Style TargetType='Button'>
              <Setter Property='Cursor' Value='Hand'/><Setter Property='Height' Value='35'/>
              <Setter Property='FontSize' Value='13'/><Setter Property='FontWeight' Value='SemiBold'/>
              <Setter Property='Background' Value='#2C2E39'/><Setter Property='Foreground' Value='#F6F7FA'/>
              <Setter Property='Template'>
                <Setter.Value>
                  <ControlTemplate TargetType='Button'>
                    <Border Name='Surface' Background='{TemplateBinding Background}' BorderThickness='1'
                            BorderBrush='Transparent' CornerRadius='8'>
                      <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Surface' Property='BorderBrush' Value='#9BA0B2'/></Trigger>
                      <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Surface' Property='BorderBrush' Value='#FFCF24'/></Trigger>
                      <Trigger Property='IsPressed' Value='True'><Setter Property='Opacity' Value='.75'/></Trigger>
                      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='.48'/></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
            <Style TargetType='ListBox'>
              <Setter Property='BorderThickness' Value='0'/><Setter Property='Background' Value='Transparent'/>
              <Setter Property='Foreground' Value='#F6F7FA'/><Setter Property='Padding' Value='0'/>
              <Setter Property='ScrollViewer.HorizontalScrollBarVisibility' Value='Disabled'/>
              <Setter Property='ScrollViewer.VerticalScrollBarVisibility' Value='Auto'/>
              <Setter Property='ScrollViewer.CanContentScroll' Value='False'/>
              <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
              <Style.Resources>
                <Style TargetType='ScrollBar'>
                  <Setter Property='Width' Value='9'/>
                  <Setter Property='Template'>
                    <Setter.Value>
                      <ControlTemplate TargetType='ScrollBar'>
                        <Track Name='PART_Track' Orientation='Vertical' IsDirectionReversed='True'>
                          <Track.Thumb>
                            <Thumb>
                              <Thumb.Template>
                                <ControlTemplate TargetType='Thumb'>
                                  <Border CornerRadius='3' Background='#656B7D' Margin='3,1,0,1'/>
                                </ControlTemplate>
                              </Thumb.Template>
                            </Thumb>
                          </Track.Thumb>
                        </Track>
                      </ControlTemplate>
                    </Setter.Value>
                  </Setter>
                </Style>
              </Style.Resources>
            </Style>
            <Style TargetType='ListBoxItem'>
              <Setter Property='Cursor' Value='Hand'/><Setter Property='Foreground' Value='#F6F7FA'/>
              <Setter Property='Template'>
                <Setter.Value>
                  <ControlTemplate TargetType='ListBoxItem'>
                    <Border Name='Row' Background='#24262F' CornerRadius='8' Height='40' Margin='0,2'
                            BorderThickness='1' BorderBrush='Transparent' Padding='10,0'>
                      <ContentPresenter VerticalAlignment='Center'/>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Row' Property='Background' Value='#30323B'/></Trigger>
                      <Trigger Property='IsSelected' Value='True'>
                        <Setter TargetName='Row' Property='Background' Value='#332F22'/>
                        <Setter TargetName='Row' Property='BorderBrush' Value='#E7BE33'/>
                        <Setter Property='Foreground' Value='#FFDA62'/>
                      </Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Style>
          </Grid.Resources>
          <Grid.RowDefinitions>
            <RowDefinition Height='65'/><RowDefinition/><RowDefinition Height='62'/>
          </Grid.RowDefinitions>
          <StackPanel>
            <StackPanel Orientation='Horizontal'>
              <Border Background='#FFCF24' Width='30' Height='30' CornerRadius='9'>
                <Path Stroke='#16171D' StrokeThickness='1.8' StrokeLineJoin='Round' StrokeStartLineCap='Round' StrokeEndLineCap='Round'
                      HorizontalAlignment='Center' VerticalAlignment='Center' Data='M1,1 H17 V13 H1 Z M8,1 V13 M8,7 H17'/>
              </Border>
              <TextBlock Text='Страницы телефона' FontSize='23' FontWeight='SemiBold' Margin='10,0,0,0'/>
            </StackPanel>
            <TextBlock Name='Introduction' Text='Выберите страницу, добавьте виджеты и задайте их порядок. Телефон можно подключить позже.'
                       FontSize='13' Foreground='#ADB3C3' Margin='0,4,0,0'/>
          </StackPanel>
          <ScrollViewer Grid.Row='1' Name='EditorFrame' VerticalScrollBarVisibility='Auto' HorizontalScrollBarVisibility='Auto'
                        Focusable='False'>
            <Grid MinWidth='752' MinHeight='372' Height='{Binding ViewportHeight, ElementName=EditorFrame}'
                  Width='{Binding ViewportWidth, ElementName=EditorFrame}'>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width='0.86*'/><ColumnDefinition Width='12'/>
                <ColumnDefinition Width='1.16*'/><ColumnDefinition Width='12'/><ColumnDefinition Width='1.12*'/>
              </Grid.ColumnDefinitions>
              <Border Style='{StaticResource Card}'>
                <Grid>
                  <Grid.RowDefinitions>
                    <RowDefinition Height='25'/><RowDefinition Height='49'/><RowDefinition/><RowDefinition Height='44'/>
                  </Grid.RowDefinitions>
                  <TextBlock Text='Страницы' Style='{StaticResource Heading}'/>
                  <TextBlock Name='PageCount' Style='{StaticResource Counter}'/>
                  <Button Grid.Row='1' Name='NewPage' Content='+  Добавить страницу' Foreground='#FFDA62'/>
                  <ListBox Grid.Row='2' Name='Pages' AutomationProperties.Name='Страницы'/>
                  <DockPanel Grid.Row='3' VerticalAlignment='Bottom'>
                    <Button Name='PageUp' Width='35' AutomationProperties.Name='Поднять страницу' ToolTip='Поднять страницу (Ctrl+↑)'>
                      <Path Stroke='#E3E6EF' StrokeThickness='1.8' Data='M0,6 L6,0 L12,6'/>
                    </Button>
                    <Button Name='PageDown' Width='35' Margin='6,0' AutomationProperties.Name='Опустить страницу' ToolTip='Опустить страницу (Ctrl+↓)'>
                      <Path Stroke='#E3E6EF' StrokeThickness='1.8' Data='M0,0 L6,6 L12,0'/>
                    </Button>
                    <Button Name='DeletePage' Foreground='#FF9CA9' Content='Удалить' AutomationProperties.Name='Удалить страницу' ToolTip='Удалить страницу (Del)'/>
                  </DockPanel>
                </Grid>
              </Border>
              <Border Grid.Column='2' Style='{StaticResource Card}'>
                <Grid>
                  <Grid.RowDefinitions>
                    <RowDefinition Height='25'/><RowDefinition Height='49'/><RowDefinition Height='37'/>
                    <RowDefinition/><RowDefinition Height='44'/>
                  </Grid.RowDefinitions>
                  <TextBlock Text='Название страницы' Style='{StaticResource Heading}'/>
                  <TextBlock Name='NameCount' Style='{StaticResource Counter}'/>
                  <TextBox Name='PageName' Grid.Row='1' Height='37' Padding='10,0' VerticalContentAlignment='Center'
                           Foreground='#F6F7FA' CaretBrush='#FFCF24' SelectionBrush='#A78712' MaxLength='24'
                           AutomationProperties.Name='Название страницы'>
                    <TextBox.Template>
                      <ControlTemplate TargetType='TextBox'>
                        <Border Name='Input' CornerRadius='8' BorderThickness='1' Background='#111217' BorderBrush='#393B48'>
                          <ScrollViewer Name='PART_ContentHost' VerticalAlignment='Center'/>
                        </Border>
                        <ControlTemplate.Triggers>
                          <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Input' Property='BorderBrush' Value='#FFCF24'/></Trigger>
                        </ControlTemplate.Triggers>
                      </ControlTemplate>
                    </TextBox.Template>
                  </TextBox>
                  <TextBlock Grid.Row='2' Text='Виджеты' Style='{StaticResource Heading}'/>
                  <TextBlock Grid.Row='2' Name='WidgetCount' Style='{StaticResource Counter}'/>
                  <ListBox Grid.Row='3' Name='Widgets' AutomationProperties.Name='Виджеты на странице'/>
                  <TextBlock Name='NoWidgets' Grid.Row='3' VerticalAlignment='Center' Foreground='#ADB3C3'
                             TextAlignment='Center' TextWrapping='Wrap' Margin='20,0' Text='Добавьте виджеты из списка справа.'/>
                  <DockPanel Grid.Row='4' VerticalAlignment='Bottom'>
                    <Button Name='WidgetUp' Width='38' AutomationProperties.Name='Поднять виджет' ToolTip='Поднять виджет (Ctrl+↑)'>
                      <Path Stroke='#E3E6EF' StrokeThickness='1.8' Data='M0,6 L6,0 L12,6'/>
                    </Button>
                    <Button Name='WidgetDown' Width='38' Margin='6,0' AutomationProperties.Name='Опустить виджет' ToolTip='Опустить виджет (Ctrl+↓)'>
                      <Path Stroke='#E3E6EF' StrokeThickness='1.8' Data='M0,0 L6,6 L12,0'/>
                    </Button>
                    <Button Name='DeleteWidget' Content='Убрать виджет' Foreground='#FF9CA9' ToolTip='Убрать виджет (Del)'/>
                  </DockPanel>
                </Grid>
              </Border>
              <Border Grid.Column='4' Style='{StaticResource Card}'>
                <Grid>
                  <Grid.RowDefinitions>
                    <RowDefinition Height='25'/><RowDefinition/><RowDefinition Height='37'/><RowDefinition Height='1.3*' MaxHeight='215'/>
                  </Grid.RowDefinitions>
                  <TextBlock Text='Расположение' Style='{StaticResource Heading}'/>
                  <Border Grid.Row='1' CornerRadius='12' Margin='0,8,0,4' Background='#0D0E13' Padding='5'>
                    <Grid Name='Preview' ClipToBounds='True'/>
                  </Border>
                  <TextBlock Grid.Row='2' Text='Добавить виджет' Style='{StaticResource Heading}'/>
                  <UniformGrid Grid.Row='3' Name='Palette' Columns='2' Margin='-3,0'/>
                </Grid>
              </Border>
            </Grid>
          </ScrollViewer>
          <Grid Grid.Row='2' Margin='0,12,0,0'>
            <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
            <TextBlock Name='Status' FontSize='13' VerticalAlignment='Center' TextWrapping='Wrap' Margin='0,0,12,0'/>
            <Button Name='Reload' Grid.Column='1' Content='Загрузить заново' Width='144' Margin='0,0,10,0' Height='42' Visibility='Collapsed'/>
            <StackPanel Grid.Column='2' Orientation='Horizontal'>
              <Button Name='Cancel' Content='Отмена' FontSize='14' Width='106' Height='42' Margin='0,0,10,0' IsCancel='True'/>
              <Button Name='Save' Content='Сохранить' FontSize='14' Width='136' Height='42' Background='#FFCF24'
                      Foreground='#14151A' ToolTip='Сохранить страницы (Ctrl+S)'/>
            </StackPanel>
          </Grid>
        </Grid>";
    }
}
