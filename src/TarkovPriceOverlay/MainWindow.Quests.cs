using System.Windows;
using System.Windows.Controls;
using TarkovPriceOverlay.Services;
using Button=System.Windows.Controls.Button;
using CheckBox=System.Windows.Controls.CheckBox;

namespace TarkovPriceOverlay;

public partial class MainWindow
{
    private QuestBook _book=new();
    private Quest[] _quests=[];
    private string _mode="";
    private bool _loadingQuest;
    private string? _expanded;
    private int _limit=20;
    private readonly Stack<Quest> _trail=new();

    private void OpenQuests()
    {
        _loadingQuest=true;
        _mode=_settings.GameMode;
        try
        {
            _quests=QuestBook.List(_mode);
            _book=QuestBook.Load(_mode);
            QuestEnabled.IsChecked=_book.Enabled;
            QuestEnabled.IsEnabled=_quests.Length>0;
            TraderFilter.ItemsSource=new[]{"全部商人"}.Concat(_quests.Where(q=>q.Trader!="藏身处").Select(q=>q.Trader).Distinct()).ToArray();
            TraderFilter.SelectedIndex=0;
            QuestScope.ItemsSource=new[]{"全部需求","上交任务","藏身处带勾","正在追踪","已完成"};
            QuestScope.SelectedIndex=_quests.Any(q=>_book.Tracked.Contains(q.Id))?3:0;
            QuestQuery.Text="";
            QuestQuery.IsEnabled=_quests.Length>0;
            _loadingQuest=false;
            FilterQuest(this,new RoutedEventArgs());
        }
        catch(Exception ex){QuestEnabled.IsEnabled=false;QuestRows.Children.Clear();QuestHint.Text=ex.Message;}
    }
    private void FilterQuest(object sender,RoutedEventArgs e)
    {
        if(_loadingQuest||QuestRows==null)return;
        TraderFilter.Visibility=QuestScope.SelectedIndex==2?Visibility.Collapsed:Visibility.Visible;
        if(QuestScope.SelectedIndex==2 && TraderFilter.SelectedIndex>0)TraderFilter.SelectedIndex=0;
        _trail.Clear();
        _expanded=null;
        _limit=20;
        QuestScroll.ScrollToTop();
        DrawQuests();
    }
    private void QuestToggle(object sender,RoutedEventArgs e)
    {
        _book.Enabled=QuestEnabled.IsChecked==true;
        SaveQuests();
    }
    private void SaveQuests()
    {
        try{_book.Save(_mode);DrawQuests();}
        catch(Exception e){OpenQuests();QuestHint.Text="保存失败 · "+e.Message;}
    }
    private static TextBlock Caption(string value,bool accent=false)
    {
        var text=new TextBlock {Text=value,TextWrapping=TextWrapping.Wrap,FontSize=12,Margin=new Thickness(0,3,0,3)};
        text.SetResourceReference(TextBlock.ForegroundProperty,accent?"AccentBrush":"MutedBrush");
        return text;
    }
    private void FocusQuest(Quest target)
    {
        _loadingQuest=true;
        QuestScope.SelectedIndex=TraderFilter.SelectedIndex=0;
        TraderFilter.Visibility=Visibility.Visible;
        QuestQuery.Text=target.Name;
        _loadingQuest=false;
        _expanded=target.Id;
        QuestScroll.ScrollToTop();
        DrawQuests();
    }
    private void DrawQuests()
    {
        QuestRows.Children.Clear();
        var term=QuestQuery.Text.Trim();
        var rows=_quests.Where(q=>(TraderFilter.SelectedIndex<=0||q.Trader==TraderFilter.SelectedItem as string)
            && q.Search.Contains(term,StringComparison.OrdinalIgnoreCase)
            && (QuestScope.SelectedIndex switch {1=>q.Trader!="藏身处",2=>q.Trader=="藏身处",3=>_book.Tracked.Contains(q.Id),4=>_book.Done.Contains(q.Id),_=>true})).ToArray();
        var trackedCount=_quests.Count(q=>_book.Tracked.Contains(q.Id));
        QuestSummary.Text=$"{_mode} · 追踪 {trackedCount} 项 · 已完成 {_quests.Count(q=>_book.Done.Contains(q.Id))}";
        QuestHint.Text=_quests.Length==0?"赛季服暂无独立任务数据":$"{rows.Length} 项 · "+(term==""?"仅上交任务和藏身处带勾材料":"点击查看材料和数量");
        if(rows.Length==0 && _quests.Length>0)QuestRows.Children.Add(Caption("没有匹配的需求。试试全部商人、全部需求或清空搜索。"));
        if(!_book.Enabled&&trackedCount>0)QuestRows.Children.Add(Caption("已保存追踪，开启「扫描高亮」后显示标记。",true));
        if(_trail.TryPeek(out var last))
        {
            var back=new Button {Content="‹ 返回 "+last.Name,Margin=new Thickness(0,0,0,5)};
            back.Click+=(_,_)=>FocusQuest(_trail.Pop());
            QuestRows.Children.Add(back);
        }
        foreach(var q in rows.Take(_limit))
        {
            var panel=new StackPanel();
            var card=new Border {Child=panel,Style=(Style)FindResource("Card"),Padding=new Thickness(9,6,9,6),Margin=new Thickness(0,0,0,5)};
            QuestRows.Children.Add(card);
            var line=new DockPanel();
            panel.Children.Add(line);
            bool tracked=_book.Tracked.Contains(q.Id),done=_book.Done.Contains(q.Id);
            var track=new CheckBox {Content="追踪",IsChecked=tracked,IsEnabled=!done,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,0,0)};
            track.SetResourceReference(CheckBox.ForegroundProperty,tracked?"AccentBrush":"TextBrush");
            track.Click+=(_,_)=>{if(tracked)_book.Tracked.Remove(q.Id);else _book.Tracked.Add(q.Id);SaveQuests();};
            DockPanel.SetDock(track,Dock.Right);line.Children.Add(track);
            var title=new Button {Background=System.Windows.Media.Brushes.Transparent,BorderThickness=new Thickness(0),Padding=new Thickness(1),HorizontalContentAlignment=System.Windows.HorizontalAlignment.Left};
            var label=new StackPanel();
            var name=Caption((_expanded==q.Id?"▾  ":"▸  ")+q.Name);
            name.SetResourceReference(TextBlock.ForegroundProperty,"TextBrush");
            name.FontSize=13;
            label.Children.Add(name);
            var level=q.Level>0?$" · Lv.{q.Level}":"";
            label.Children.Add(Caption($"{q.Trader}{level} · "+(done?"已完成":q.Trader=="藏身处"?$"{q.Needs.Length} 种需带勾":$"{q.Needs.Length} 项上交需求"),tracked));
            title.Content=label;
            title.Click+=(_,_)=>{_expanded=_expanded==q.Id?null:q.Id;DrawQuests();};
            line.Children.Add(title);
            if(_expanded!=q.Id)continue;
            foreach(var need in q.Needs)
            {
                var names=string.Join(" / ",need.Names.OrderByDescending(x=>term!=""&&x.Contains(term,StringComparison.OrdinalIgnoreCase)).Take(4))+(need.Names.Length>4?$" 等 {need.Names.Length} 种":"");
                var text=Caption(names+" · "+need.Label,true);
                text.ToolTip=new TextBlock {Text=string.Join(" / ",need.Names),MaxWidth=360,TextWrapping=TextWrapping.Wrap};
                panel.Children.Add(text);
            }
            if(q.Trader=="藏身处")panel.Children.Add(Caption("仅列出需带勾的材料，非完整升级清单。"));
            foreach(var goal in q.Goals)panel.Children.Add(Caption("· "+goal));
            void Jump(string prefix,Quest target)
            {
                var jump=new Button {Content=prefix+" · "+target.Name,Margin=new Thickness(0,2,0,2),ToolTip=target.Name};
                jump.Click+=(_,_)=>{
                    _trail.Push(q);
                    FocusQuest(target);
                };
                panel.Children.Add(jump);
            }
            foreach(var link in q.Before)
                if(_quests.FirstOrDefault(x=>x.Id==link.Id) is Quest prev)Jump("前置需"+link.State,prev);
            foreach(var next in _quests.Where(x=>x.Before.Any(l=>l.Id==q.Id)))Jump("后续关联",next);
            var finish=new Button{Content=done?"撤销完成":"标为完成并停止追踪",Margin=new Thickness(0,6,0,0)};
            finish.Click+=(_,_)=>{if(done)_book.Done.Remove(q.Id);else{_book.Done.Add(q.Id);_book.Tracked.Remove(q.Id);}SaveQuests();};
            panel.Children.Add(finish);
        }
        if(rows.Length>_limit)
        {
            var more=new Button{Content="继续加载 · 剩余 "+(rows.Length-_limit)};
            more.Click+=(_,_)=>{_limit+=20;DrawQuests();};
            QuestRows.Children.Add(more);
        }
    }
}
