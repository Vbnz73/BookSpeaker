using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BookSpeaker.App.Views;

public partial class HelpWindow : Window
{
    private readonly List<HelpTopic> _topics =
    [
        new("Первый запуск и быстрый старт", @"Первое знакомство помогает открыть книгу, выбрать голос, проверить звук и освоить основные кнопки.
Если вы закрыли его или пропустили, его можно открыть снова: меню «Справка» → «Повторить первое знакомство». После установки интернет для чтения книг не требуется.

1. Нажмите «Открыть книгу...» или перетащите файл книги в окно.
2. Выберите голос в списке сверху. Встроенные голоса Piper — Mari и Дедок; также доступны установленные 64-разрядные голоса SAPI5.
3. Нажмите «Тест голоса», чтобы проверить звук.
4. Нажмите «Читать». Книга начнёт звучать с текущего абзаца.

Поддерживаются файлы FB2, FB2.ZIP и TXT. При повторном открытии книги приложение старается восстановить последнюю позицию чтения.

Если книга открыта, но звук не начинается, сначала проверьте выбранный голос и громкость."),
        new("Чтение и управление", @"Кнопка «Читать» начинает чтение с текущего выбранного абзаца.
«Пауза» временно останавливает воспроизведение; повторное нажатие продолжает его.
«Стоп» завершает чтение. Позиция сохраняется.
Кнопки «Пред. абзац» и «След. абзац» перемещают выделение по книге.
Двойной щелчок по абзацу начинает чтение с него.

Скорость и громкость регулируются ползунками в нижней части окна.
Размер текста меняется кнопками A− и A+ или сочетанием Ctrl и колеса мыши.
Кнопка темы переключает светлое и тёмное оформление."),
        new("Поиск и копирование", @"Поле «Найти» ищет слово или фразу в тексте открытой книги без учёта регистра.
Ctrl+F переводит курсор в поле поиска.
Enter показывает следующее совпадение, Shift+Enter — предыдущее.
Рядом с кнопками отображается количество найденных совпадений и текущий номер.

При переходе к совпадению нужный фрагмент выделяется в тексте.
Текст абзацев доступен для обычного выделения мышью или клавиатурой.
Чтобы скопировать выделенный текст, нажмите Ctrl+C.

Поиск и переход к найденному месту не меняют позицию озвучивания и не запускают чтение."),
        new("Закладки", @"Кнопка «Закладки» открывает список закладок текущей книги.
Чтобы добавить закладку, выберите нужный абзац и создайте закладку в окне управления.
Закладкам можно задавать названия и заметки, их можно переименовывать и удалять.

Закладки сохраняются отдельно для каждой книги.
Переход к закладке перемещает выделение к нужному месту, но сам по себе не запускает озвучивание и не меняет позицию чтения.
Если текст книги немного изменился, приложение пытается найти место по сохранённому фрагменту текста."),
        new("Горячие клавиши", @"Ctrl+O — открыть книгу.
Ctrl+Пробел — начать чтение или поставить его на паузу.
Ctrl+Enter — читать с выбранного абзаца.
Ctrl+Shift+S — остановить чтение.
Ctrl+Вверх / Ctrl+Вниз — предыдущий / следующий абзац.
Alt+Влево / Alt+Вправо — предыдущий / следующий абзац.
Ctrl+F — перейти к поиску.
Enter — следующее совпадение; Shift+Enter — предыдущее.
Ctrl++ / Ctrl+- — увеличить / уменьшить размер текста.
Ctrl+0 — вернуть стандартный размер текста.
F1 — открыть это руководство."),
        new("Если что-то не работает", @"Нет звука:
• Нажмите «Тест голоса».
• Проверьте громкость в BookSpeaker и громкость Windows.
• Убедитесь, что выбран доступный голос. Нажмите «Обновить», чтобы перечитать список голосов.

Голос не появился:
• Встроенные голоса Mari и Дедок работают через Piper.
• Также можно использовать установленные 64-разрядные голоса SAPI5.
• Mari и Дедок входят в установочный комплект BookSpeaker; отдельно скачивать Python или голосовые модели не нужно.
• Если вы только что установили Piper runtime вручную, полностью закройте и снова запустите BookSpeaker: речевые движки обнаруживаются при запуске приложения.
• После перезапуска нажмите «Обновить», чтобы перечитать список голосов.
• Если голоса всё равно не появились, откройте «Диагностика».

Книга не открывается:
• Убедитесь, что файл имеет формат FB2, FB2.ZIP или TXT.
• Попробуйте открыть файл ещё раз через кнопку «Открыть книгу...».
• Если проблема повторяется, откройте «Диагностика» и сохраните сведения об ошибке.

Не удаётся найти слово:
• Проверьте раскладку клавиатуры и точность запроса.
• Поиск выполняется по тексту каждого блока книги; он не объединяет слова из соседних абзацев.")
    ];

    private readonly List<SearchMatch> _matches = [];
    private int _currentMatch = -1;

    public HelpWindow()
    {
        InitializeComponent();
        TopicsList.ItemsSource = _topics;
        TopicsList.SelectedIndex = 0;
    }

    private void TopicsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TopicsList.SelectedItem is HelpTopic topic)
            HelpTextBox.Text = topic.Title + Environment.NewLine + Environment.NewLine + topic.Content;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RebuildMatches();

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        var direction = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift ? -1 : 1;
        MoveToMatch(_currentMatch + direction);
        SearchBox.Focus();
        e.Handled = true;
    }

    private void RebuildMatches()
    {
        _matches.Clear();
        _currentMatch = -1;
        var query = SearchBox.Text.Trim();
        if (query.Length == 0)
        {
            SearchStatus.Text = string.Empty;
            return;
        }

        for (var topicIndex = 0; topicIndex < _topics.Count; topicIndex++)
        {
            var content = _topics[topicIndex].Title
                + Environment.NewLine + Environment.NewLine
                + _topics[topicIndex].Content;
            var offset = 0;
            while (offset < content.Length)
            {
                var found = content.IndexOf(query, offset, StringComparison.CurrentCultureIgnoreCase);
                if (found < 0)
                    break;

                _matches.Add(new SearchMatch(topicIndex, found, Math.Min(query.Length, content.Length - found)));
                offset = found + Math.Max(1, query.Length);
            }
        }

        if (_matches.Count == 0)
        {
            SearchStatus.Text = "Совпадений нет";
            return;
        }

        MoveToMatch(0);
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => MoveToMatch(_currentMatch - 1);
    private void Next_Click(object sender, RoutedEventArgs e) => MoveToMatch(_currentMatch + 1);

    private void MoveToMatch(int index)
    {
        if (_matches.Count == 0)
            return;

        _currentMatch = (index % _matches.Count + _matches.Count) % _matches.Count;
        var match = _matches[_currentMatch];
        TopicsList.SelectedIndex = match.TopicIndex;
        var start = Math.Clamp(match.Start, 0, HelpTextBox.Text.Length);
        var length = Math.Clamp(match.Length, 0, HelpTextBox.Text.Length - start);
        // Не перехватываем фокус у строки поиска: пользователь может продолжать вводить запрос.
        HelpTextBox.Select(start, length);
        HelpTextBox.ScrollToLine(HelpTextBox.GetLineIndexFromCharacterIndex(start));
        SearchStatus.Text = $"{_currentMatch + 1} из {_matches.Count}";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private sealed record HelpTopic(string Title, string Content);
    private sealed record SearchMatch(int TopicIndex, int Start, int Length);
}