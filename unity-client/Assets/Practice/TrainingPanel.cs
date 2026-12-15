using UnityEngine;
using UnityEngine.UIElements;
using DrivingSimulator.Vehicles;

namespace DrivingSimulator.Practice
{
    /// <summary>Экран рабочего места. В режиме VR те же данные выводятся на панель в кабине.</summary>
    sealed class TrainingPanel
    {
        readonly VisualElement overlay, hud, choices;
        readonly Label eyebrow, heading, course, caption, description, navigation, title, instruction, speed, help;
        readonly Button accept, alternate;
        readonly Button[] rows = new Button[3];
        readonly PracticeSession session;
        readonly WheelControls wheel;
        int shownSpeed = -1;
        string previous;
        bool external;
        int previousCourse = -1;

        public TrainingPanel(VisualElement root, DusterPractice practice, WheelControls controls)
        {
            session = practice.Session;
            wheel = controls;
            overlay = root.Q("overlay");
            hud = root.Q("hud");
            choices = root.Q("options");
            eyebrow = root.Q<Label>("eyebrow");
            heading = root.Q<Label>("heading");
            course = root.Q<Label>("course");
            caption = root.Q<Label>("caption");
            description = root.Q<Label>("description");
            navigation = root.Q<Label>("navigation");
            title = root.Q<Label>("title");
            instruction = root.Q<Label>("instruction");
            speed = root.Q<Label>("speed");
            help = root.Q<Label>("help");
            accept = root.Q<Button>("accept");
            alternate = root.Q<Button>("alternate");
            accept.clicked += practice.Confirm;
            alternate.clicked += practice.Alternate;
            for (int i = 0; i < rows.Length; i++)
            {
                int n = i;
                rows[i] = root.Q<Button>("row" + i);
                rows[i].clicked += () => {
                    if (session.Review.Active) session.Review.SelectRow(n);
                    else if (session.Menu) session.Move(n - session.Selected);
                };
            }
        }

        static void Visible(VisualElement element, bool on)
        {
            var display = on ? DisplayStyle.Flex : DisplayStyle.None;
            if (element.style.display.keyword != StyleKeyword.Undefined || element.style.display.value != display)
                element.style.display = display;
        }

        public void Draw(DusterRunningGear car, bool reverse)
        {
            Visible(hud,session.Driving);
            Visible(overlay,!session.Driving);
            if (session.Driving)
            {
                previous = null;
                int kmh = Mathf.RoundToInt(car.SpeedMps * 3.6f);
                int key = kmh * 2 + (reverse ? 1 : 0);
                if (shownSpeed != key)
                {
                    shownSpeed = key;
                    speed.text = (reverse ? "R" : "D") + "    " + kmh + " км/ч";
                }
                title.text = session.Title(session.Current);
                instruction.text = session.Status;
                if (external != wheel.Connected || previousCourse != session.Current)
                {
                    external = wheel.Connected;
                    previousCourse = session.Current;
                    help.text = (external ? "Руль и педали  ·  Кнопка D/R" :
                        "W — газ  ·  S / Пробел — тормоз  ·  A, D — руль  ·  Q — D/R") +
                        "  ·  C — камера  ·  ПКМ — обзор  ·  R — заново  ·  Tab — меню  ·  Enter — завершить";
                }
                return;
            }
            var review = session.Review;
            string state = $"{session.Menu}/{session.Selected}/{review.Revision}/{session.ResultTitle}/{session.ResultDetail}/{wheel.Name}/{(wheel.Configuring ? wheel.Prompt : "")}";
            if (state == previous) return;
            previous = state;
            int count = 0, selected = 0;
            course.text = caption.text = alternate.text = "";
            if (wheel.Configuring)
            {
                eyebrow.text = "УПРАВЛЕНИЕ";
                heading.text = "Руль и педали";
                description.text = wheel.Prompt;
                accept.text = "Enter — Записать";
                alternate.text = "Tab — Отмена";
                navigation.text = "Delete — Сбросить привязки и перейти на клавиатуру";
            }
            else if (review.Active)
            {
                eyebrow.text = review.Listing ? "СОХРАНЁННЫЕ РЕЗУЛЬТАТЫ" : "РАЗБОР";
                heading.text = review.Title;
                course.text = review.Course;
                count = review.RowCount;
                selected = review.SelectedRow;
                caption.text = review.Caption;
                description.text = review.Text;
                if (review.HasRows)
                {
                    accept.text = review.Pinned ? "Enter — Сравнить" : "Enter — Открыть";
                    alternate.text = review.Pinned ? "Tab — Отменить" : "Пробел — Выбрать пару";
                    navigation.text = "↑ ↓ — выбор попытки   ·   Tab — Назад   ·   H — Закрыть";
                }
                else
                {
                    accept.text = "Enter — Назад";
                    if (review.DetailCount > 1) alternate.text = "↓ — Далее";
                    navigation.text = review.DetailCount > 1 ? "↑ ↓ — Листать   ·   H — Закрыть" : "H — Закрыть историю";
                }
            }
            else if (session.Menu)
            {
                eyebrow.text = "АВТОДРОМ     /     КАТЕГОРИЯ B";
                heading.text = "Выбор упражнения";
                count = 3;
                selected = session.Selected;
                caption.text = session.Versions;
                description.text = session.Brief;
                accept.text = "Enter — Начать";
                alternate.text = "H — История";
                navigation.text = "↑ ↓ — выбор   ·   F2 — руль и педали   ·   " + wheel.Name;
            }
            else
            {
                eyebrow.text = "РЕЗУЛЬТАТ ПОПЫТКИ";
                heading.text = session.ResultTitle;
                course.text = session.Title(session.Current);
                caption.text = session.ResultInfo;
                description.text = session.ResultDetail;
                accept.text = "R — Повторить";
                alternate.text = "H — История";
                navigation.text = (session.DetailCount > 1 ? "↑ ↓ — ошибки   ·   " : "") +
                    (session.ResultId != null ? "V — Сравнить с предыдущей   ·   " : "") + "Tab — Меню";
            }
            Visible(course,!string.IsNullOrEmpty(course.text));
            Visible(caption,!string.IsNullOrEmpty(caption.text));
            Visible(alternate,!string.IsNullOrEmpty(alternate.text));
            Visible(choices,count > 0);
            for (int i = 0; i < rows.Length; i++)
            {
                Visible(rows[i],i < count);
                if (i >= count) continue;
                rows[i].text = review.Active ? review.Row(i) : $"0{i+1}     {session.Title(i)}";
                rows[i].EnableInClassList("selected",i == selected);
            }
        }
    }
}
