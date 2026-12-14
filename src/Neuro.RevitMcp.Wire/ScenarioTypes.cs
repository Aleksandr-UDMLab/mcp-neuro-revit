// [ai-assisted]
using System;

namespace Neuro.RevitMcp.Wire
{
    /// <summary>
    /// Один именованный типизированный шаг проверки плагина.
    /// Заполняются только поля своего kind: context, uiAssert, uiActions, elementCount или categoryCount.
    /// </summary>
    public sealed class ScenarioStep
    {
        /// <summary>Уникальное имя шага для отчёта.</summary>
        public string? Name { get; set; }

        /// <summary>Вид шага: context, uiAssert, uiActions, elementCount или categoryCount.</summary>
        public string? Kind { get; set; }

        /// <summary>Селектор контрола для uiAssert.</summary>
        public ScenarioUiSelector? Selector { get; set; }

        /// <summary>Ожидаемое состояние контрола для uiAssert. Пусто — проверка только наличия.</summary>
        public ScenarioUiExpectation? Expect { get; set; }

        /// <summary>Шаги существующего ui_batch для uiActions.</summary>
        public ScenarioUiAction[]? Actions { get; set; }

        /// <summary>BuiltInCategory для elementCount/categoryCount, например OST_Walls.</summary>
        public string? Category { get; set; }

        /// <summary>Включать экземпляры в elementCount. По умолчанию true.</summary>
        public bool? IncludeInstances { get; set; }

        /// <summary>Включать типы в elementCount. По умолчанию false.</summary>
        public bool? IncludeTypes { get; set; }

        /// <summary>Ограничить elementCount элементами активного вида.</summary>
        public bool? FilterVisibleInCurrentView { get; set; }

        /// <summary>Ожидание числового результата elementCount/categoryCount.</summary>
        public ScenarioNumericExpectation? Count { get; set; }

        /// <summary>Максимум прочитанных элементов elementCount, 1–500. По умолчанию 100.</summary>
        public int? MaxElements { get; set; }

        /// <summary>Ожидаемое имя активного вида для context.</summary>
        public string? ViewName { get; set; }

        /// <summary>Ожидаемый ViewType активного вида для context.</summary>
        public string? ViewType { get; set; }

        /// <summary>Ожидаемый масштаб активного вида для context.</summary>
        public int? ViewScale { get; set; }

        /// <summary>Ожидание элемента uiAssert в миллисекундах, 0–10000. По умолчанию 1000.</summary>
        public int? TimeoutMilliseconds { get; set; }
    }

    /// <summary>
    /// Селектор UI Automation: окно и хотя бы один критерий automationId/name/controlType.
    /// </summary>
    public sealed class ScenarioUiSelector
    {
        /// <summary>Подстрока заголовка окна.</summary>
        public string? WindowTitle { get; set; }

        /// <summary>AutomationId контрола — предпочтительный стабильный ключ.</summary>
        public string? AutomationId { get; set; }

        /// <summary>Имя контрола или подстрока имени.</summary>
        public string? Name { get; set; }

        /// <summary>Button, CheckBox, ComboBox, Edit, Text и т.п.</summary>
        public string? ControlType { get; set; }

        /// <summary>true — имя должно совпасть полностью.</summary>
        public bool? Exact { get; set; }
    }

    /// <summary>
    /// Ожидаемое состояние контрола. Все заданные поля должны совпасть.
    /// </summary>
    public sealed class ScenarioUiExpectation
    {
        /// <summary>false — контрол должен отсутствовать; true или пусто — должен существовать.</summary>
        public bool? Exists { get; set; }

        /// <summary>Видимый текст (value, а если его нет — name) должен равняться строке.</summary>
        public string? TextEquals { get; set; }

        /// <summary>Видимый текст (value, а если его нет — name) должен содержать строку.</summary>
        public string? TextContains { get; set; }

        /// <summary>Точное значение ValuePattern.</summary>
        public string? ValueEquals { get; set; }

        /// <summary>Подстрока значения ValuePattern.</summary>
        public string? ValueContains { get; set; }

        /// <summary>Точное имя контрола.</summary>
        public string? NameEquals { get; set; }

        /// <summary>Подстрока имени контрола.</summary>
        public string? NameContains { get; set; }

        /// <summary>Ожидаемый ControlType, с префиксом ControlType. или без него.</summary>
        public string? ControlTypeEquals { get; set; }

        /// <summary>Ожидаемое состояние TogglePattern, например On/Off/Indeterminate.</summary>
        public string? ToggleState { get; set; }

        /// <summary>Ожидаемое состояние ExpandCollapsePattern.</summary>
        public string? ExpandCollapseState { get; set; }

        /// <summary>Ожидаемая доступность контрола.</summary>
        public bool? IsEnabled { get; set; }

        /// <summary>Ожидаемый признак нахождения вне экрана.</summary>
        public bool? IsOffscreen { get; set; }

        /// <summary>Ожидаемое состояние SelectionItemPattern.</summary>
        public bool? IsSelected { get; set; }
    }

    /// <summary>
    /// Один шаг существующего ui_batch. Файловые действия и screenshot здесь не представлены.
    /// </summary>
    public sealed class ScenarioUiAction
    {
        /// <summary>find, state, click, toggle, select, setValue, scroll, bringIntoView, wait или delay.</summary>
        public string? Action { get; set; }

        /// <summary>Handle элемента; внутри пакета можно сослаться на сохранённый handle как @имя.</summary>
        public string? Handle { get; set; }

        /// <summary>AutomationId контрола.</summary>
        public string? AutomationId { get; set; }

        /// <summary>Имя контрола или подстрока имени.</summary>
        public string? Name { get; set; }

        /// <summary>Button, CheckBox, ComboBox, Edit, Text и т.п.</summary>
        public string? ControlType { get; set; }

        /// <summary>Подстрока заголовка окна.</summary>
        public string? WindowTitle { get; set; }

        /// <summary>Handle окна из ui_list_windows.</summary>
        public string? WindowHandle { get; set; }

        /// <summary>true — имя должно совпасть полностью.</summary>
        public bool? Exact { get; set; }

        /// <summary>Имя пункта для select.</summary>
        public string? ItemName { get; set; }

        /// <summary>Новое значение для setValue. В отчёт не копируется.</summary>
        public string? Value { get; set; }

        /// <summary>up, down, left или right для scroll.</summary>
        public string? Direction { get; set; }

        /// <summary>small, large или page для scroll.</summary>
        public string? Amount { get; set; }

        /// <summary>Таймаут wait в миллисекундах, 100–10000.</summary>
        public int? TimeoutMilliseconds { get; set; }

        /// <summary>Длительность delay в миллисекундах, 1–5000.</summary>
        public int? Milliseconds { get; set; }

        /// <summary>Сохранить найденный handle под этим именем для следующих шагов пакета.</summary>
        public string? StoreAs { get; set; }

        /// <summary>true — использовать handle предыдущего успешного шага.</summary>
        public bool? UseLastHandle { get; set; }
    }

    /// <summary>
    /// Числовое ожидание. Операторы: equals, notEquals, greaterThan, greaterOrEqual, lessThan, lessOrEqual, between.
    /// </summary>
    public sealed class ScenarioNumericExpectation
    {
        /// <summary>Оператор сравнения. Пусто — equals.</summary>
        public string? Operator { get; set; }

        /// <summary>Первое ожидаемое число; для between — нижняя граница включительно.</summary>
        public double? Value { get; set; }

        /// <summary>Верхняя граница between включительно.</summary>
        public double? SecondValue { get; set; }

        /// <summary>Допустимая абсолютная погрешность для equals.</summary>
        public double? Tolerance { get; set; }
    }
}
