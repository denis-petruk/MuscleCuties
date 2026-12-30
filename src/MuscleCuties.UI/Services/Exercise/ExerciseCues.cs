using System.Text.RegularExpressions;

namespace MuscleCuties.UI.Services.Exercise;

/// <summary>The technique cues of one catalog exercise, in the order she needs them: set-up, movement, feel or
/// finish, and the most common mistake.</summary>
public sealed record ExerciseCueEntry(int ExerciseId, string[] English, string[] Russian);

/// <summary>Technique cues bundled with the app, keyed by exercise id like <see cref="ExerciseAssetMap"/>. An
/// exercise that is not listed shows the note the server sent.</summary>
public static class ExerciseCues
{
    // Catalog notes that the cues below already say in a clearer way. Any other note is new to the app, may carry a
    // safety condition, and is therefore shown as a cue of its own.
    private static readonly HashSet<string> ReplacedNotes = new(StringComparer.Ordinal)
    {
        "Move with controlled tempo and steady breathing.",
        "Keep the ribs stacked, drive through the feet, and finish with the glutes instead of the lower back.",
        "Push the hips back, keep the load close, and stop when the hamstrings limit the range.",
        "Use a controlled range, keep the target joint aligned, and stop if the movement causes sharp pain.",
        "Brace before descending, keep the whole foot planted, and let the knees track with the toes.",
        "Set the shoulder blades, pull with the elbows, and control the return.",
        "Keep the torso stable, use a controlled lowering phase, and avoid forcing painful range.",
        "Brace while breathing normally and stop before the spine loses position.",
        "Lie supine on a comfortable floor surface with knees bent, feet planted hip-width apart, brace ribs down, and extend the hips through the glutes without overarching the lower back.",
        "Verify approved sliders and a low-friction sliding surface before starting. Bridge the hips smoothly, extend legs out under control, and pull heels back toward hips without cramping or lumbar arching.",
        "Stand shoulder-width apart with ribs stacked over pelvis, sit down under control keeping knees tracking over toes, and drive evenly through the whole foot without added external load.",
        "Step backward under control with the front heel planted and torso tall, lower cleanly through the front hip and knee, and press through the front foot without relying on hand support.",
        "Set a stationary split stance on the floor with both feet grounded (no elevated bench). Lower vertically with front heel down and front knee tracking over toes; finish all reps on each side.",
        "Confirm a secure fixed anchor at mid-torso height before pulling. Set posture, draw elbows back past the ribs without shrugging, and never rely on an unverified door or foot setup.",
        "Confirm a secure anchor behind mid-chest height, take a stable staggered stance, press forward with shoulders packed down, and control the return.",
        "Step evenly onto the band center with feet shoulder-width apart, pin elbows near the ribs, curl smoothly through rising band tension, and control the full lowering phase."
    };

    private static readonly ExerciseCueEntry[] Entries =
    [
        // Barbell Hip Thrust
        new(1,
        [
            "Shoulder blades on the bench, padded bar across your hips.",
            "Push through your heels and lift your hips until your body is level.",
            "Pause for a second at the top with your glutes squeezed.",
            "Keep your ribs down; don't finish the lift by arching your back."
        ],
        [
            "Обопритесь лопатками о скамью, гриф с мягкой накладкой лежит на тазу.",
            "Отталкивайтесь пятками и поднимайте таз, пока корпус не станет ровным.",
            "Наверху сожмите ягодицы и задержитесь на секунду.",
            "Не дожимайте поясницей: рёбра опущены, спина не прогибается."
        ]),
        // Machine Hip Thrust
        new(2,
        [
            "Set the pad across your hips and your feet hip-width on the plate.",
            "Press the pad up through your heels, then lower it for two counts.",
            "At the top your shins are upright and your glutes are tight.",
            "Don't let the weight drop onto the stops between reps."
        ],
        [
            "Валик лежит на сгибе бёдер, стопы на платформе на ширине таза.",
            "Выжмите валик вверх через пятки и опускайте на два счёта.",
            "В верхней точке голени стоят вертикально, ягодицы сжаты.",
            "Не бросайте вес на упоры между повторениями."
        ]),
        // B-Stance Hip Thrust
        new(3,
        [
            "Shoulder blades on the bench, working foot flat, other heel slightly ahead.",
            "Lift your hips by pushing almost only through the working foot.",
            "Feel the glute of the working side; the other leg just balances.",
            "Don't let your hips turn; keep both hip bones level."
        ],
        [
            "Лопатки на скамье, рабочая стопа стоит ровно, другая чуть впереди на пятке.",
            "Поднимайте таз, отталкиваясь почти только рабочей ногой.",
            "Работает ягодица опорной стороны, вторая нога лишь держит равновесие.",
            "Не разворачивайте таз: обе стороны на одной высоте."
        ]),
        // Single-Leg Glute Bridge
        new(4,
        [
            "Lie on your back, one foot planted, other knee held in.",
            "Push through the planted heel and lift your hips off the floor.",
            "Hold the top for a second, then lower slowly.",
            "Don't let the free side of your hips drop."
        ],
        [
            "Лягте на спину: одна стопа на полу, другое колено подтянуто к груди.",
            "Отталкивайтесь пяткой опорной ноги и поднимайте таз.",
            "Задержитесь наверху на секунду и медленно опуститесь.",
            "Следите, чтобы таз не проваливался на сторону свободной ноги."
        ]),
        // Cable Pull-Through
        new(5,
        [
            "Face away from a low cable and hold the rope between your legs.",
            "Push your hips back, then stand up by driving them forward.",
            "Finish tall with your glutes tight and your arms relaxed.",
            "Don't pull the rope with your arms or drop into a squat."
        ],
        [
            "Встаньте спиной к нижнему блоку и возьмите канат между ног.",
            "Отведите таз назад, затем выпрямитесь, подавая его вперёд.",
            "Вверху стойте прямо: ягодицы напряжены, руки расслаблены.",
            "Не тяните канат руками и не уходите в присед."
        ]),
        // 45 Degree Back Extension
        new(6,
        [
            "Set the pad just below your hip bones so you can bend freely.",
            "Lower with a flat back, then lift until your body is straight.",
            "Press your hips into the pad and feel your glutes lift you.",
            "Stop at a straight line; don't lean back past it."
        ],
        [
            "Поставьте валик чуть ниже тазовых костей, чтобы свободно наклоняться.",
            "Опускайтесь с ровной спиной и поднимайтесь до прямой линии тела.",
            "Прижимайте таз к валику: поднимают вас ягодицы.",
            "Не прогибайтесь назад дальше прямой линии."
        ]),
        // Kneeling Cable Kickback
        new(7,
        [
            "Get on all fours facing the low cable, strap secured on one ankle.",
            "Push that heel back and up until your thigh meets your body line.",
            "Pause, squeeze the glute, and bring the knee back slowly.",
            "Don't swing the leg or let your lower back sag."
        ],
        [
            "Встаньте на четвереньки лицом к нижнему блоку, манжету закрепите на лодыжке.",
            "Отводите пятку назад и вверх, пока бедро не окажется на линии корпуса.",
            "Сожмите ягодицу и медленно верните колено под себя.",
            "Не машите ногой и не проваливайте поясницу."
        ]),
        // Romanian Deadlift
        new(8,
        [
            "Stand hip-width with the bar at your thighs and your knees soft.",
            "Push your hips back and slide the bar down close to your legs.",
            "When the back of your thighs feels stretched, stand up through your hips.",
            "Don't round your back to reach lower."
        ],
        [
            "Встаньте на ширине таза, гриф у бёдер, колени чуть согнуты.",
            "Отводите таз назад и ведите гриф вниз вплотную к ногам.",
            "Когда задняя часть бедра натянется, вставайте, подавая таз вперёд.",
            "Не округляйте спину, чтобы опуститься ниже."
        ]),
        // Deficit RDL
        new(9,
        [
            "Stand on a low, stable plate, the bar at your thighs.",
            "Push your hips back and slide the bar below your knees.",
            "Go only as deep as your back stays flat, then stand tall.",
            "Don't chase the extra depth by bending your spine."
        ],
        [
            "Встаньте на низкую устойчивую платформу, гриф у бёдер.",
            "Отводите таз назад и опускайте гриф ниже колен, не отводя его от ног.",
            "Опускайтесь, пока спина остаётся ровной, затем полностью выпрямитесь.",
            "Не добирайте глубину за счёт округления спины."
        ]),
        // Dumbbell RDL
        new(10,
        [
            "Hold a dumbbell in each hand in front of your thighs, knees soft.",
            "Slide the dumbbells down your legs while your hips move back.",
            "Come up when you feel the stretch at the back of your thighs.",
            "Don't let the dumbbells drift forward, away from your legs."
        ],
        [
            "Держите гантели перед бёдрами, колени слегка согнуты.",
            "Ведите гантели вдоль ног вниз, пока таз уходит назад.",
            "Почувствуйте растяжение сзади бедра и вернитесь вверх.",
            "Не уводите гантели вперёд от ног."
        ]),
        // Single-Leg RDL
        new(11,
        [
            "Stand on one leg, knee soft, weight in front of you.",
            "Tip forward from the hip as the free leg reaches straight behind you.",
            "Press the whole foot into the floor to stand back up.",
            "Don't open your hips to the side; both hip bones face the floor."
        ],
        [
            "Встаньте на одну ногу, колено мягкое, вес перед собой.",
            "Наклоняйтесь от бедра, вытягивая свободную ногу назад.",
            "Поднимайтесь, отталкиваясь от пола всей стопой опорной ноги.",
            "Не раскрывайте таз в сторону: обе его стороны смотрят в пол."
        ]),
        // Seated Leg Curl
        new(12,
        [
            "Line up your knees with the machine's pivot and lock the thigh pad.",
            "Pull your heels down and back under the seat.",
            "Squeeze the back of your thighs, then let the pad rise slowly.",
            "Don't lift your hips off the seat to move more weight."
        ],
        [
            "Колени на одной линии с осью тренажёра, бёдра прижаты валиком.",
            "Тяните пятки вниз и назад, под сиденье.",
            "Сожмите заднюю часть бедра и медленно верните валик вверх.",
            "Не отрывайте таз от сиденья ради большего веса."
        ]),
        // Lying Leg Curl
        new(13,
        [
            "Lie face down with your knees just past the bench edge.",
            "Set the roller just above your heels and curl it toward your glutes.",
            "Lower for two or three counts until your legs are almost straight.",
            "Don't let your hips pop up off the bench."
        ],
        [
            "Лягте на живот так, чтобы колени были сразу за краем скамьи.",
            "Валик чуть выше пяток: подтягивайте его к ягодицам.",
            "Опускайте на два-три счёта, почти до прямых ног.",
            "Не отрывайте таз от скамьи."
        ]),
        // Nordic Curl
        new(14,
        [
            "Kneel on a soft mat with your ankles held firmly in place.",
            "Keep hips and shoulders in one line and lean forward slowly.",
            "Catch yourself with your hands, then push lightly to come back.",
            "Don't bend at the hips; go less far if you can't control it."
        ],
        [
            "Встаньте на колени на мягкий коврик, лодыжки надёжно закреплены.",
            "Держите корпус и бёдра в одной линии и медленно наклоняйтесь вперёд.",
            "У пола подставьте руки и слегка оттолкнитесь, чтобы вернуться.",
            "Не сгибайтесь в тазу; если не удерживаете, сократите амплитуду."
        ]),
        // Good Morning
        new(15,
        [
            "Rest the bar on your upper back and stand with soft knees.",
            "Push your hips back and tip your chest forward with a flat back.",
            "Stop when the back of your thighs is tight, then stand up.",
            "Don't squat, and don't let the bar roll to your neck."
        ],
        [
            "Положите гриф на верх спины, колени слегка согнуты.",
            "Отводите таз назад и наклоняйте корпус с ровной спиной.",
            "Когда задняя часть бедра натянется, вернитесь вверх.",
            "Не приседайте и не давайте грифу скатываться на шею."
        ]),
        // Back Squat
        new(16,
        [
            "Rest the bar on your upper back, not your neck, hands wide.",
            "Breathe in, tighten your stomach, and sit down with knees over your toes.",
            "Push your whole foot into the floor to stand up.",
            "Don't let your knees fall inward or your heels lift."
        ],
        [
            "Положите гриф на верх спины, не на шею, руки шире плеч.",
            "Вдохните, напрягите живот и опускайтесь, колени идут по линии носков.",
            "Вставайте, отталкиваясь от пола всей стопой.",
            "Не сводите колени внутрь и не отрывайте пятки."
        ]),
        // Hack Squat
        new(17,
        [
            "Press your back and hips flat against the pad, feet mid-platform.",
            "Release the safety stops and bend your knees slowly.",
            "Push through your whole foot; leave a slight bend at the top.",
            "Don't let your hips curl off the pad at the bottom."
        ],
        [
            "Прижмите спину и таз к подушке, стопы на середине платформы.",
            "Снимите упоры и медленно сгибайте колени.",
            "Выжимайте всей стопой, наверху оставляйте колени чуть согнутыми.",
            "Не отрывайте таз от подушки в нижней точке."
        ]),
        // Leg Press
        new(18,
        [
            "Sit with your lower back on the pad, feet shoulder-width on the plate.",
            "Bend your knees toward your chest, then press the plate away.",
            "Stop just before your knees lock straight.",
            "Don't go so deep that your hips roll off the seat."
        ],
        [
            "Прижмите поясницу к спинке, стопы на платформе на ширине плеч.",
            "Сгибайте колени к груди и выжимайте платформу от себя.",
            "Остановитесь чуть раньше полного выпрямления коленей.",
            "Не опускайте платформу так низко, чтобы таз отрывался от сиденья."
        ]),
        // Goblet Squat
        new(19,
        [
            "Hold one dumbbell upright against your chest, elbows down.",
            "Sit down between your knees and keep your chest tall.",
            "At the bottom your elbows sit inside your knees; push up evenly.",
            "Don't let the dumbbell pull you forward onto your toes."
        ],
        [
            "Держите гантель вертикально у груди, локти направлены вниз.",
            "Садитесь между коленями, грудь остаётся поднятой.",
            "Внизу локти внутри коленей; вставайте, отталкиваясь всей стопой.",
            "Не давайте гантели утянуть вас вперёд, на носки."
        ]),
        // Bulgarian Split Squat
        new(20,
        [
            "Rest your back foot on a bench, front foot well forward.",
            "Lower straight down until your front thigh is close to level.",
            "Push up through the front heel; the back leg only helps you balance.",
            "Don't push off the bench with your back foot."
        ],
        [
            "Положите заднюю стопу на скамью, переднюю выставьте подальше вперёд.",
            "Опускайтесь вертикально, пока переднее бедро не станет почти горизонтальным.",
            "Поднимайтесь через пятку передней ноги, задняя лишь держит равновесие.",
            "Не отталкивайтесь от скамьи задней ногой."
        ]),
        // Walking Lunge
        new(21,
        [
            "Stand tall with clear floor ahead and your weights at your sides.",
            "Step forward, lower the back knee toward the floor, then step through.",
            "Keep each step long enough that your front heel stays down.",
            "Don't walk on one line; keep your feet hip-width for balance."
        ],
        [
            "Встаньте прямо, вес по бокам, впереди свободное место.",
            "Шагните вперёд, опустите заднее колено к полу и сразу идите дальше.",
            "Делайте шаг такой длины, чтобы передняя пятка не отрывалась.",
            "Не ставьте стопы на одну линию: сохраняйте ширину таза."
        ]),
        // Step-Up
        new(22,
        [
            "Choose a firm box about knee height or lower.",
            "Put your whole foot on it and stand up through that leg.",
            "Step down slowly and feel the glute of the top leg.",
            "Don't bounce off the foot on the floor."
        ],
        [
            "Выберите устойчивую опору не выше колена.",
            "Поставьте на неё всю стопу и поднимитесь за счёт этой ноги.",
            "Спускайтесь медленно: ягодица верхней ноги держит вес.",
            "Не подпрыгивайте с ноги, стоящей на полу."
        ]),
        // Reverse Lunge
        new(23,
        [
            "Stand hip-width with your weights hanging at your sides.",
            "Step back onto the ball of your foot and lower the back knee.",
            "Push through the front heel to bring your feet together.",
            "Don't lean on the back leg; keep your weight over the front foot."
        ],
        [
            "Встаньте на ширине таза, вес свободно держите по бокам.",
            "Шагните назад на носок и опустите заднее колено к полу.",
            "Оттолкнитесь пяткой передней ноги и приставьте стопу.",
            "Не переносите вес на заднюю ногу: опора на переднюю стопу."
        ]),
        // Seated Hip Abduction Lean
        new(24,
        [
            "Sit with the pads outside your knees, then lean forward from the hips.",
            "Hold the handles and push your knees apart.",
            "Pause at the widest point and feel the side of your glutes.",
            "Don't let the pads snap back together."
        ],
        [
            "Сядьте, валики снаружи коленей, и наклонитесь вперёд от бёдер.",
            "Держитесь за ручки и разводите колени в стороны.",
            "Задержитесь в крайней точке: работает боковая часть ягодиц.",
            "Не давайте валикам резко сомкнуться обратно."
        ]),
        // Seated Hip Abduction Upright
        new(25,
        [
            "Sit tall, back against the pad, rollers at your knees.",
            "Open your legs smoothly as far as feels comfortable.",
            "Bring them back in for two slow counts.",
            "Don't rock your body to start the movement."
        ],
        [
            "Сядьте прямо, спина прижата к спинке, валики у коленей.",
            "Плавно разводите ноги настолько, насколько вам удобно.",
            "Сводите их обратно медленно, на два счёта.",
            "Не раскачивайте корпус, чтобы сдвинуть вес."
        ]),
        // Standing Cable Abduction
        new(26,
        [
            "Stand side-on to the low cable with the strap on your far ankle.",
            "Hold the frame and move that leg out to the side.",
            "Go only as far as your hips stay level, then return slowly.",
            "Don't lean your body away to lift the leg higher."
        ],
        [
            "Встаньте боком к нижнему блоку, манжета на дальней ноге.",
            "Держитесь за стойку и отводите эту ногу в сторону.",
            "Отводите, пока таз остаётся ровным, и возвращайте медленно.",
            "Не отклоняйте корпус, чтобы поднять ногу выше."
        ]),
        // Banded Lateral Walk
        new(27,
        [
            "Place the band above your knees and stand with soft knees.",
            "Step sideways, then bring the other foot in slowly.",
            "Keep the band tight on every step; feel the sides of your hips.",
            "Don't let your knees cave in or your feet touch."
        ],
        [
            "Наденьте ленту чуть выше коленей и слегка присядьте.",
            "Шагайте в сторону, вторую ногу подставляйте медленно.",
            "Лента натянута на каждом шаге, работает бок ягодиц.",
            "Не сводите колени и не ставьте стопы вплотную."
        ]),
        // Side-Lying Abduction
        new(28,
        [
            "Lie on your side in a straight line, lower knee bent for balance.",
            "Lift the top leg slightly behind you, toes pointing forward.",
            "Pause at the top and lower it without touching down.",
            "Don't roll your hips backward as the leg rises."
        ],
        [
            "Лягте на бок в одну линию, нижнюю ногу согните для устойчивости.",
            "Поднимайте верхнюю ногу чуть назад, носок смотрит вперёд.",
            "Задержитесь наверху и опускайте, не касаясь нижней ноги.",
            "Не заваливайте таз назад, когда поднимаете ногу."
        ]),
        // Copenhagen Plank
        new(29,
        [
            "Lie on your side, forearm down, top leg resting on a stable bench.",
            "Lift your hips until your body makes one straight line.",
            "Press the top leg into the bench and keep breathing.",
            "Don't let your hips sag; put your knee on the bench if needed."
        ],
        [
            "Лягте на бок, опора на предплечье, верхняя нога на устойчивой скамье.",
            "Поднимите таз, чтобы тело вытянулось в одну линию.",
            "Давите верхней ногой на скамью и дышите ровно.",
            "Не проваливайте таз; если тяжело, опирайтесь на скамью коленом."
        ]),
        // Seated Adduction Machine
        new(30,
        [
            "Set a comfortable starting width, pads inside your knees.",
            "Squeeze your legs together without a jerk.",
            "Hold closed for a second, then open slowly.",
            "Don't let the weight pull your legs wider than feels comfortable."
        ],
        [
            "Настройте комфортную ширину, валики с внутренней стороны коленей.",
            "Сводите ноги плавно, без рывка.",
            "Задержитесь на секунду и медленно разводите обратно.",
            "Не позволяйте весу разводить ноги шире, чем вам удобно."
        ]),
        // Pull-Up
        new(31,
        [
            "Hang from the bar with hands just wider than your shoulders.",
            "Pull your shoulders down, then drive your elbows toward your ribs.",
            "Bring your chin over the bar and lower all the way with control.",
            "Don't kick or swing to get up."
        ],
        [
            "Повисните на перекладине, хват чуть шире плеч.",
            "Опустите плечи и тяните локти вниз, к рёбрам.",
            "Поднимите подбородок над перекладиной и подконтрольно опуститесь.",
            "Не дёргайте ногами и не раскачивайтесь."
        ]),
        // Lat Pulldown
        new(32,
        [
            "Lock your thighs under the pad and take a wide grip.",
            "Pull the bar to your upper chest, elbows pointing down.",
            "Let the bar rise slowly until the sides of your back stretch.",
            "Don't lean far back or pull the bar behind your neck."
        ],
        [
            "Зафиксируйте бёдра под валиком, хват шире плеч.",
            "Тяните рукоять к верху груди, локти направлены вниз.",
            "Медленно отпускайте, пока бока спины не растянутся.",
            "Не отклоняйтесь сильно назад и не тяните рукоять за голову."
        ]),
        // Chest Supported Row
        new(33,
        [
            "Lie with your chest on the pad and let your arms hang down.",
            "Row your elbows up and back toward your hips.",
            "Squeeze your shoulder blades together for a second.",
            "Don't lift your chest off the pad to finish the rep."
        ],
        [
            "Лягте грудью на опору, руки свободно опущены.",
            "Тяните локти вверх и назад, к тазу.",
            "На секунду сведите лопатки.",
            "Не отрывайте грудь от опоры, чтобы дотянуть."
        ]),
        // Seated Cable Row
        new(34,
        [
            "Sit tall with your feet on the plate and your knees soft.",
            "Pull the handle to your waist, elbows close to your sides.",
            "Let your arms go long again without rounding your back.",
            "Don't rock back and forth to move the weight."
        ],
        [
            "Сядьте прямо, стопы на упоре, колени чуть согнуты.",
            "Тяните рукоять к поясу, локти идут вдоль корпуса.",
            "Выпрямляйте руки обратно, не округляя спину.",
            "Не раскачивайтесь вперёд и назад ради веса."
        ]),
        // Single-Arm DB Row
        new(35,
        [
            "Put one hand and knee on a bench, back flat, dumbbell hanging down.",
            "Pull the dumbbell toward your hip, not your armpit.",
            "Lower it to a straight arm and let the shoulder blade slide forward.",
            "Don't twist your body to lift the dumbbell higher."
        ],
        [
            "Обопритесь рукой и коленом о скамью, спина ровная, гантель внизу.",
            "Тяните гантель к тазу, а не к подмышке.",
            "Опускайте до прямой руки, давая лопатке уйти вперёд.",
            "Не скручивайте корпус, чтобы поднять гантель выше."
        ]),
        // Straight-Arm Pulldown
        new(36,
        [
            "Stand facing the high cable, arms long with soft elbows.",
            "Sweep the bar down to your thighs in a wide arc.",
            "Feel the sides of your back, then let it rise to eye level.",
            "Don't bend your elbows and turn it into a pushdown."
        ],
        [
            "Встаньте лицом к верхнему блоку, руки вытянуты, локти мягкие.",
            "Опускайте рукоять к бёдрам по широкой дуге.",
            "Почувствуйте бока спины и верните рукоять до уровня глаз.",
            "Не сгибайте локти: это не разгибание на трицепс."
        ]),
        // Face Pull
        new(37,
        [
            "Set the rope at face height and step back until it's tight.",
            "Pull the rope toward your eyes and spread your hands apart.",
            "Finish with your elbows high and your shoulder blades together.",
            "Don't lean back; pick a lighter weight instead."
        ],
        [
            "Закрепите канат на уровне лица и отойдите, чтобы он натянулся.",
            "Тяните канат к глазам и разводите кисти в стороны.",
            "В конце локти высоко, лопатки сведены.",
            "Не отклоняйтесь назад, лучше возьмите вес легче."
        ]),
        // DB Shoulder Press
        new(38,
        [
            "Sit with your back supported, dumbbells at shoulder height.",
            "Press up until your arms are straight over your shoulders.",
            "Lower to ear level for two slow counts.",
            "Don't arch your lower back to push the last reps."
        ],
        [
            "Сядьте с опорой для спины, гантели на уровне плеч.",
            "Выжимайте вверх, пока руки не выпрямятся над плечами.",
            "Опускайте до уровня ушей медленно, на два счёта.",
            "Не прогибайте поясницу, чтобы дожать последние повторения."
        ]),
        // Machine Shoulder Press
        new(39,
        [
            "Adjust the seat so the handles start level with your shoulders.",
            "Press the handles up smoothly and stop short of locking out.",
            "Keep your head and back against the pad on the way down.",
            "Don't let your shoulders creep up to your ears."
        ],
        [
            "Отрегулируйте сиденье: рукояти на уровне плеч.",
            "Плавно выжимайте вверх, не вставляя локти до упора.",
            "Опуская, держите голову и спину прижатыми к спинке.",
            "Не поднимайте плечи к ушам."
        ]),
        // Incline DB Press
        new(40,
        [
            "Set a low incline and hold the dumbbells over your chest.",
            "Lower them to the sides of your upper chest, elbows slightly tucked.",
            "Press up and feel the top of your chest work.",
            "Don't flare your elbows straight out to the sides."
        ],
        [
            "Поставьте невысокий наклон скамьи, гантели над грудью.",
            "Опускайте к верху груди, локти немного прижаты к корпусу.",
            "Выжимайте вверх, работает верхняя часть груди.",
            "Не разводите локти строго в стороны."
        ]),
        // Machine Chest Press
        new(41,
        [
            "Set the seat so the handles are level with your mid-chest.",
            "Push the handles forward while your shoulder blades stay on the pad.",
            "Return slowly until your elbows are just behind your body.",
            "Don't let the weight stack slam between reps."
        ],
        [
            "Отрегулируйте сиденье: рукояти на уровне середины груди.",
            "Выжимайте вперёд, лопатки прижаты к спинке.",
            "Возвращайте медленно, пока локти не уйдут чуть за корпус.",
            "Не давайте плиткам ударяться между повторениями."
        ]),
        // Push-Up
        new(42,
        [
            "Place your hands under your shoulders, body straight from head to heels.",
            "Lower your chest to just above the floor, elbows angled back.",
            "Push the floor away until your arms are straight.",
            "Don't let your hips sag; drop to your knees if they do."
        ],
        [
            "Ладони под плечами, тело прямое от головы до пяток.",
            "Опускайте грудь почти до пола, локти направлены назад под углом.",
            "Отталкивайтесь от пола, пока руки не выпрямятся.",
            "Не проваливайте таз; если не получается, встаньте на колени."
        ]),
        // Cable Lateral Raise
        new(43,
        [
            "Stand side-on to the low cable, handle in your far hand.",
            "Raise your arm out to shoulder height with a soft elbow.",
            "Lower slowly; the cable keeps your shoulder working all the way.",
            "Don't lean away from the machine to start the lift."
        ],
        [
            "Встаньте боком к нижнему блоку, рукоять в дальней руке.",
            "Поднимайте руку в сторону до уровня плеча, локоть мягкий.",
            "Опускайте медленно: трос держит нагрузку до конца.",
            "Не отклоняйтесь от тренажёра, чтобы начать движение."
        ]),
        // DB Lateral Raise
        new(44,
        [
            "Stand tall with light dumbbells at your sides, palms facing in.",
            "Lift them out to the sides until your arms are level.",
            "Lead with your elbows and feel the outside of your shoulders.",
            "Don't swing your hips to throw the weight up."
        ],
        [
            "Встаньте прямо, лёгкие гантели по бокам, ладони к корпусу.",
            "Поднимайте руки в стороны до параллели с полом.",
            "Ведите движение локтями: работает боковая часть плеч.",
            "Не подбрасывайте вес движением таза."
        ]),
        // Reverse Pec Deck
        new(45,
        [
            "Sit facing the pad with the handles level with your shoulders.",
            "Open your arms back in a wide arc, elbows slightly bent.",
            "Stop when your arms are in line with your body, then return slowly.",
            "Don't push your chest off the pad for momentum."
        ],
        [
            "Сядьте лицом к спинке, рукояти на уровне плеч.",
            "Разводите руки назад по широкой дуге, локти чуть согнуты.",
            "Остановитесь на линии корпуса и медленно вернитесь.",
            "Не отталкивайтесь грудью от спинки ради инерции."
        ]),
        // Incline DB Curl
        new(46,
        [
            "Sit back on an incline bench and let your arms hang straight down.",
            "Curl the dumbbells up while your elbows stay pointing at the floor.",
            "Lower all the way for a gentle stretch in your biceps.",
            "Don't bring your elbows forward to help."
        ],
        [
            "Откиньтесь на наклонную скамью, руки свободно висят.",
            "Сгибайте руки, локти всё время направлены в пол.",
            "Опускайте до конца, до мягкого растяжения бицепса.",
            "Не выводите локти вперёд, чтобы помочь себе."
        ]),
        // Cable Curl
        new(47,
        [
            "Stand close to the low cable with your elbows at your sides.",
            "Curl the bar toward your shoulders without moving your upper arms.",
            "Hold the top for a second; the cable keeps pulling.",
            "Don't lean back as the bar comes up."
        ],
        [
            "Встаньте близко к нижнему блоку, локти у корпуса.",
            "Поднимайте рукоять к плечам, двигаются только предплечья.",
            "Задержитесь наверху на секунду: трос продолжает тянуть.",
            "Не отклоняйтесь назад, когда рукоять идёт вверх."
        ]),
        // Overhead Cable Extension
        new(48,
        [
            "Face away from the cable, rope behind your head, feet shoulder-width.",
            "Straighten your arms overhead, elbows beside your head.",
            "Bend slowly until you feel the back of your arms stretch.",
            "Don't let your elbows drift wide or your back arch."
        ],
        [
            "Встаньте спиной к блоку, канат за головой, стопы на ширине плеч.",
            "Выпрямляйте руки вверх, локти у головы.",
            "Медленно сгибайте до растяжения задней части рук.",
            "Не разводите локти и не прогибайте поясницу."
        ]),
        // Rope Pushdown
        new(49,
        [
            "Hold the rope with your elbows pinned to your sides.",
            "Push down and spread the rope ends beside your thighs.",
            "Squeeze the back of your arms, then return to elbow height.",
            "Don't lean your body weight onto the rope."
        ],
        [
            "Возьмите канат, локти прижмите к бокам.",
            "Разгибайте руки вниз и разводите концы каната у бёдер.",
            "Сожмите заднюю часть рук и верните канат до уровня локтей.",
            "Не наваливайтесь на канат весом тела."
        ]),
        // Dead Bug
        new(50,
        [
            "Lie on your back, arms up, knees bent over your hips.",
            "Breathe out and lower the opposite arm and leg toward the floor.",
            "Keep your lower back pressed down the whole time.",
            "Don't go so low that your back lifts off the floor."
        ],
        [
            "Лягте на спину, руки вверх, колени согнуты над тазом.",
            "На выдохе опускайте к полу противоположные руку и ногу.",
            "Поясница всё время прижата к полу.",
            "Не опускайте ниже, если поясница отрывается."
        ]),
        // Ab Wheel Rollout
        new(51,
        [
            "Kneel on a mat with the wheel under your shoulders.",
            "Tighten your stomach and roll forward slowly.",
            "Go only as far as you can hold, then pull the wheel back.",
            "Don't let your lower back sag."
        ],
        [
            "Встаньте на колени на коврик, ролик под плечами.",
            "Напрягите живот и медленно катите вперёд.",
            "Катите, пока держите корпус, затем подтяните ролик назад.",
            "Не проваливайте поясницу."
        ]),
        // Hollow Hold
        new(52,
        [
            "Lie on your back and press your lower back into the floor.",
            "Lift your shoulders and legs a little, arms reaching long.",
            "Take small breaths while your stomach stays tight.",
            "Don't let your back lift; raise your legs or bend your knees."
        ],
        [
            "Лягте на спину и прижмите поясницу к полу.",
            "Приподнимите плечи и ноги, руки вытяните.",
            "Дышите коротко, живот всё время напряжён.",
            "Не отрывайте поясницу: поднимите ноги выше или согните колени."
        ]),
        // Cable Crunch
        new(53,
        [
            "Kneel facing the high cable and hold the handle in front of your face.",
            "Curl your ribs toward your hips as you breathe out.",
            "Feel your stomach do the work, then unroll slowly.",
            "Don't sit back on your heels or pull with your arms."
        ],
        [
            "Встаньте на колени лицом к верхнему блоку, рукоять перед лицом.",
            "На выдохе скручивайтесь, приближая рёбра к тазу.",
            "Работает живот; выпрямляйтесь медленно.",
            "Не садитесь на пятки и не тяните руками."
        ]),
        // Pallof Press
        new(54,
        [
            "Stand side-on to the cable with the handle at your chest.",
            "Press your hands straight out and hold for two seconds.",
            "Feel your waist stopping the pull to the side.",
            "Don't let your hips or shoulders turn toward the machine."
        ],
        [
            "Встаньте боком к блоку, рукоять у груди.",
            "Выпрямите руки перед собой и держите две секунды.",
            "Почувствуйте, как корпус сопротивляется тяге в сторону.",
            "Не давайте тазу и плечам развернуться к тренажёру."
        ]),
        // Bird Dog
        new(55,
        [
            "Start on all fours, hands under shoulders, knees under hips.",
            "Reach one arm forward and the opposite leg back.",
            "Hold for two seconds with your hips level, then switch.",
            "Don't lift the leg so high that your back arches."
        ],
        [
            "Встаньте на четвереньки: ладони под плечами, колени под тазом.",
            "Вытяните одну руку вперёд, противоположную ногу назад.",
            "Задержитесь на две секунды с ровным тазом и смените сторону.",
            "Не поднимайте ногу так высоко, чтобы прогибалась спина."
        ]),
        // Side Plank
        new(56,
        [
            "Lie on your side with your elbow under your shoulder, feet stacked.",
            "Lift your hips until head, hips and feet are in one line.",
            "Breathe evenly and feel the lower side of your waist.",
            "Don't roll forward or let your hips drop; bend your knees if needed."
        ],
        [
            "Лягте на бок, локоть под плечом, стопы одна на другой.",
            "Поднимите таз: голова, таз и стопы на одной линии.",
            "Дышите ровно, работает нижний бок.",
            "Не заваливайтесь вперёд и не опускайте таз; можно согнуть колени."
        ]),
        // Suitcase Carry
        new(57,
        [
            "Pick up one weight beside you with a flat back, like a suitcase.",
            "Walk slowly in a straight line with short steps.",
            "Keep both shoulders level; your waist holds you upright.",
            "Don't lean away from the weight."
        ],
        [
            "Поднимите вес сбоку с ровной спиной, как чемодан.",
            "Идите медленно по прямой короткими шагами.",
            "Плечи на одном уровне, корпус держит вас прямо.",
            "Не отклоняйтесь в сторону, противоположную весу."
        ]),
        // Standing Calf Raise
        new(58,
        [
            "Stand on the platform, shoulders under the pads, hands on the handles.",
            "Rise onto your toes as high as you can.",
            "Pause at the top, then slowly lower your heels to the platform.",
            "Don't bounce out of the bottom."
        ],
        [
            "Встаньте на платформу, плечи под валиками, руки на ручках.",
            "Поднимайтесь на носки как можно выше.",
            "Задержитесь вверху и медленно опустите пятки на платформу.",
            "Не пружиньте в нижней точке."
        ]),
        // Seated Calf Raise
        new(59,
        [
            "Sit with the pad just above your knees, toes on the plate.",
            "Lift your heels by pushing through the balls of your feet.",
            "Lower until you feel your calves stretch, then go again.",
            "Don't pull the pad up with your hands."
        ],
        [
            "Сядьте, валик на бёдрах у коленей, носки на платформе.",
            "Поднимайте пятки, отталкиваясь передней частью стопы.",
            "Опускайте до растяжения икр и повторяйте.",
            "Не помогайте руками поднимать валик."
        ]),
        // Rock Climbing
        new(60,
        [
            "Before every climb, check your harness, knot and partner, or the mats.",
            "Push with your legs and keep your arms long between moves.",
            "Stay on easy routes and rest between climbs.",
            "Don't hold your breath or grip harder than you need."
        ],
        [
            "Перед каждым подъёмом проверьте страховку, узел и партнёра или маты.",
            "Толкайтесь ногами, руки между перехватами держите прямыми.",
            "Выбирайте лёгкие трассы и отдыхайте между подъёмами.",
            "Не задерживайте дыхание и не сжимайте зацепы сильнее, чем нужно."
        ]),
        // Hip Thrust
        new(61,
        [
            "Sit with your upper back against a stable bench, weight on your hips.",
            "Tuck your chin and raise your hips to knee height.",
            "Keep your knees in line with your feet and squeeze your glutes.",
            "Don't push up onto your toes."
        ],
        [
            "Сядьте у устойчивой скамьи, верх спины на краю, вес на тазу.",
            "Чуть опустите подбородок и поднимите таз до уровня коленей.",
            "Колени смотрят туда же, куда стопы, ягодицы сжаты.",
            "Не поднимайтесь на носки."
        ]),
        // Single-Leg Romanian Deadlift
        new(62,
        [
            "Hold a dumbbell in the hand opposite your standing leg.",
            "Lower it toward your shin as your chest and back leg move together.",
            "Touch a wall lightly if your balance wobbles.",
            "Don't drop fast; go down slowly with a flat back."
        ],
        [
            "Возьмите гантель в руку, противоположную опорной ноге.",
            "Опускайте её к голени: корпус и задняя нога движутся вместе.",
            "Если теряете равновесие, слегка придерживайтесь за стену.",
            "Не падайте вниз: опускайтесь медленно и с ровной спиной."
        ]),
        // Leg Extension
        new(63,
        [
            "Line up your knees with the pivot, pad low on your shins.",
            "Straighten your legs smoothly.",
            "Hold for a second, feel the front of your thighs, lower slowly.",
            "Don't kick the weight up."
        ],
        [
            "Сядьте глубоко: колени у оси тренажёра, валик внизу голеней.",
            "Плавно выпрямляйте ноги.",
            "Задержитесь на секунду: работает передняя часть бедра.",
            "Не выбрасывайте вес рывком."
        ]),
        // Glute Bridge
        new(64,
        [
            "Lie on your back, feet flat; hold a padded bar across your hips.",
            "Press your feet down and raise your hips.",
            "Make a straight line from shoulders to knees and hold a second.",
            "Don't let your knees fall outward or inward."
        ],
        [
            "Лягте на спину, стопы на полу, гриф с накладкой на тазу.",
            "Надавите стопами в пол и поднимите таз.",
            "Вытяните линию от плеч до коленей и задержитесь на секунду.",
            "Не разваливайте колени в стороны и не сводите их."
        ]),
        // Cable Glute Kickback
        new(65,
        [
            "Stand facing the low cable, strap on one ankle, hands on the frame.",
            "Lean slightly forward and press that leg straight back.",
            "Stop when your glute is tight, then return slowly.",
            "Don't arch your back to lift the leg higher."
        ],
        [
            "Встаньте лицом к нижнему блоку, манжета на лодыжке, руки на стойке.",
            "Слегка наклонитесь и отводите прямую ногу назад.",
            "Остановитесь, когда ягодица напряжена, и медленно вернитесь.",
            "Не прогибайте поясницу, чтобы поднять ногу выше."
        ]),
        // Cable Hip Abduction
        new(66,
        [
            "Strap the ankle farther from the machine and stand tall.",
            "Sweep the leg out with your toes pointing forward.",
            "Pause when you feel the outside of your hip working.",
            "Don't turn your toes up; keep the work on the hip."
        ],
        [
            "Закрепите манжету на дальней от тренажёра ноге и встаньте прямо.",
            "Уводите ногу в сторону, носок смотрит вперёд.",
            "Задержитесь, когда почувствуете работу сбоку бедра.",
            "Не разворачивайте носок вверх: нагрузка уйдёт на переднюю часть бедра."
        ]),
        // Back Extension
        new(67,
        [
            "Secure your ankles and hold your hands together at your chest.",
            "Bend at the hips, then raise your body in one smooth move.",
            "Finish level and hold for a second.",
            "Don't swing up fast or throw your head back."
        ],
        [
            "Закрепите ноги и сложите руки перед грудью.",
            "Наклонитесь от бёдер и плавно поднимите корпус.",
            "Закончите на прямой линии и задержитесь на секунду.",
            "Не поднимайтесь рывком и не запрокидывайте голову."
        ]),
        // Calf Raise
        new(68,
        [
            "Stand on a low step, hands on your hips or on a wall for balance.",
            "Press up onto the balls of your feet.",
            "Hold for a second, feel your calves, then lower for two counts.",
            "Don't roll onto the outer edges of your feet."
        ],
        [
            "Встаньте на низкую ступеньку, руки на поясе или на стене для опоры.",
            "Поднимитесь на переднюю часть стоп.",
            "Задержитесь на секунду, почувствуйте икры, опускайтесь на два счёта.",
            "Не заваливайте стопы наружу."
        ]),
        // Incline Push-Up
        new(69,
        [
            "Put your hands on a stable bench and step your feet back.",
            "Bring your chest to the bench with your body in one line.",
            "Press away; a higher surface makes it easier.",
            "Don't poke your head forward to reach the bench."
        ],
        [
            "Поставьте ладони на край устойчивой скамьи и отойдите ногами назад.",
            "Опускайте грудь к краю, тело остаётся в одной линии.",
            "Отжимайтесь вверх: чем выше опора, тем легче.",
            "Не тянитесь к скамье головой."
        ]),
        // Incline Dumbbell Press
        new(70,
        [
            "Plant your feet and pull your shoulder blades into the incline bench.",
            "Bring the dumbbells down slowly until you feel a light chest stretch.",
            "Push them up and slightly together over your shoulders.",
            "Don't bang the dumbbells or lift your shoulder blades at the top."
        ],
        [
            "Упритесь стопами в пол, сведите лопатки и прижмите их к скамье.",
            "Медленно опускайте гантели до лёгкого растяжения груди.",
            "Выжимайте вверх и чуть навстречу друг другу над плечами.",
            "Не стукайте гантелями и не отрывайте лопатки от скамьи."
        ]),
        // Dumbbell Row
        new(71,
        [
            "Bend forward with a flat back, free hand on something solid.",
            "Lead with your elbow and lift the dumbbell to your side.",
            "Pause at the top, feel your upper back, then lower slowly.",
            "Don't shrug your shoulder toward your ear."
        ],
        [
            "Наклонитесь с ровной спиной, свободной рукой обопритесь о прочную опору.",
            "Ведите локоть вверх и поднимайте гантель к боку.",
            "Задержитесь, почувствуйте верх спины и медленно опустите.",
            "Не поднимайте плечо к уху."
        ]),
        // Single-Arm Cable Row
        new(72,
        [
            "Stand or sit square to the cable with the handle in one hand.",
            "Pull the elbow straight back past your ribs.",
            "Let the cable draw your arm forward slowly before the next rep.",
            "Don't turn your chest toward the working arm."
        ],
        [
            "Встаньте или сядьте лицом к блоку, рукоять в одной руке.",
            "Отводите локоть прямо назад, за линию рёбер.",
            "Перед новым повторением медленно выпрямите руку вслед за тросом.",
            "Не разворачивайте грудь вслед за рабочей рукой."
        ]),
        // Assisted Pull-Up
        new(73,
        [
            "Choose enough help from the machine or band, then grip the bar.",
            "Pull your elbows down until your chin is near the bar.",
            "Lower for three counts until your arms are almost straight.",
            "Don't let the support bounce you up; keep the pull steady."
        ],
        [
            "Подберите поддержку тренажёра или ленты и возьмитесь за перекладину.",
            "Тяните локти вниз, пока подбородок не окажется у перекладины.",
            "Опускайтесь на три счёта, почти до прямых рук.",
            "Не отпружинивайте от опоры: тянитесь ровно."
        ]),
        // Overhead Press
        new(74,
        [
            "Stand with your feet hip-width and the weight at your collarbones.",
            "Squeeze your glutes and press the weight straight overhead.",
            "Finish with your arms by your ears, then lower to your collarbones.",
            "Don't lean back or push with your legs."
        ],
        [
            "Встаньте на ширине таза, вес на уровне ключиц.",
            "Напрягите ягодицы и выжимайте вес прямо над головой.",
            "Вверху руки у ушей, затем верните вес к ключицам.",
            "Не отклоняйтесь назад и не помогайте ногами."
        ]),
        // Lateral Raise
        new(75,
        [
            "Choose a light weight and keep your shoulders low.",
            "Raise your arms to the sides, a little in front of your body.",
            "Stop at shoulder height and lower for two counts.",
            "Don't lift your shoulders toward your ears."
        ],
        [
            "Возьмите лёгкий вес и опустите плечи.",
            "Поднимайте руки в стороны и чуть вперёд от корпуса.",
            "Остановитесь на высоте плеч и опускайте на два счёта.",
            "Не тяните плечи к ушам."
        ]),
        // Rear Delt Fly
        new(76,
        [
            "Bend forward with a flat back and let light weights hang under you.",
            "Raise your arms out to the sides with soft elbows.",
            "Feel the back of your shoulders, then lower slowly.",
            "Don't jerk your chest up as you lift."
        ],
        [
            "Наклонитесь с ровной спиной, лёгкий вес держите под собой.",
            "Разводите руки в стороны, локти мягкие.",
            "Почувствуйте заднюю часть плеч и медленно опустите.",
            "Не поднимайте корпус рывком вместе с руками."
        ]),
        // Biceps Curl
        new(77,
        [
            "Stand tall, weights at your sides, palms facing forward.",
            "Bend your elbows and bring the weights to shoulder height.",
            "Lower for three counts until your arms are straight.",
            "Don't swing your back to lift the last reps."
        ],
        [
            "Встаньте прямо, вес по бокам, ладони смотрят вперёд.",
            "Сгибайте локти и поднимайте вес до уровня плеч.",
            "Опускайте на три счёта до прямых рук.",
            "Не помогайте спиной на последних повторениях."
        ]),
        // Triceps Pressdown
        new(78,
        [
            "Stand facing the high cable with the bar at chest height.",
            "Press the bar down until your arms are straight.",
            "Let it rise slowly and stop when your forearms are level.",
            "Don't let your elbows travel forward with the bar."
        ],
        [
            "Встаньте лицом к верхнему блоку, рукоять на уровне груди.",
            "Жмите рукоять вниз до прямых рук.",
            "Отпускайте медленно, пока предплечья не станут горизонтально.",
            "Не уводите локти вперёд вслед за рукоятью."
        ]),
        // Copenhagen Side Plank
        new(79,
        [
            "Elbow under your shoulder, top knee or foot on a stable bench.",
            "Raise your hips and bring the lower leg up toward the bench.",
            "Feel the inner thigh of the top leg working.",
            "Don't hold too long; finish the set when your hips start to drop."
        ],
        [
            "Локоть под плечом, верхнее колено или стопа на устойчивой скамье.",
            "Поднимите таз и подтяните нижнюю ногу к скамье.",
            "Работает внутренняя часть бедра верхней ноги.",
            "Не терпите через силу: когда таз опускается, закончите подход."
        ]),
        // Cable Woodchop
        new(80,
        [
            "Set the cable high and stand side-on, both hands on the handle.",
            "Pull the handle down across your body to the far hip.",
            "Turn your hips and shoulders together and return slowly.",
            "Don't pull with your arms alone."
        ],
        [
            "Закрепите рукоять вверху, встаньте боком и возьмите её обеими руками.",
            "Ведите рукоять вниз через корпус к дальнему бедру.",
            "Таз и плечи поворачиваются вместе, возврат медленный.",
            "Не тяните одними руками."
        ]),
        // Plank
        new(81,
        [
            "Put your elbows under your shoulders and your toes on the floor.",
            "Lift into one straight line from head to heels.",
            "Squeeze your glutes and stomach, and breathe evenly.",
            "Don't let your hips sag or point up."
        ],
        [
            "Локти под плечами, носки на полу.",
            "Вытянитесь в одну линию от головы до пяток.",
            "Напрягите ягодицы и живот, дышите ровно.",
            "Не проваливайте таз и не поднимайте его вверх."
        ]),
        // Hanging Knee Raise
        new(82,
        [
            "Hang from a secure bar with straight arms, shoulders pulled down.",
            "Breathe out and bring your knees up toward your chest.",
            "Lower your legs slowly until they are straight.",
            "Don't swing between reps."
        ],
        [
            "Повисните на надёжной перекладине, руки прямые, плечи опущены.",
            "На выдохе подтягивайте колени к груди.",
            "Медленно опускайте ноги, пока они не выпрямятся.",
            "Не раскачивайтесь между повторениями."
        ]),
        // Reverse Crunch
        new(83,
        [
            "Lie on your back with knees over your hips, hands on the floor.",
            "Curl your hips off the floor, bringing your knees to your chest.",
            "Lower your hips slowly and keep your stomach tight.",
            "Don't throw your legs to lift your hips."
        ],
        [
            "Лягте на спину, колени над тазом, ладони на полу.",
            "Скручивайте таз вверх, подтягивая колени к груди.",
            "Опускайте таз плавно, живот держите напряжённым.",
            "Не забрасывайте ноги, чтобы поднять таз."
        ]),
        // Bike Intervals
        new(84,
        [
            "Set the saddle so your knee is slightly bent at the lowest pedal.",
            "Pedal hard in each work block, then spin easily in the rest.",
            "When you push, you can say only a few words.",
            "Don't start the first interval flat out; save some for the last."
        ],
        [
            "Отрегулируйте седло: в нижней точке педали колено чуть согнуто.",
            "В рабочем отрезке крутите мощно, в паузе легко.",
            "Во время ускорения получается сказать лишь пару слов.",
            "Не выкладывайтесь в первом интервале: оставьте силы на последний."
        ]),
        // HIIT Intervals
        new(85,
        [
            "Warm up for a few minutes and clear the space around you.",
            "Work hard in the short blocks and move gently between them.",
            "Keep every round at the same quality, not just the first.",
            "Don't rush the moves; slow down when your form slips."
        ],
        [
            "Разомнитесь несколько минут и освободите место вокруг.",
            "В коротких отрезках работайте активно, между ними двигайтесь спокойно.",
            "Держите одинаковое качество в каждом раунде.",
            "Не гонитесь за скоростью: если техника сбивается, замедлитесь."
        ]),
        // Cycling Intervals
        new(86,
        [
            "Warm up easily and choose a clear, safe stretch if you ride outside.",
            "Raise your speed in the hard parts and keep your pedaling even.",
            "Relax your shoulders and hold the bars lightly.",
            "Don't stop dead after an effort; keep your legs turning."
        ],
        [
            "Разогрейтесь в лёгком темпе; на улице выберите свободный участок.",
            "В быстрых отрезках прибавляйте скорость, но крутите ровно.",
            "Плечи расслаблены, руль держите мягко.",
            "Не останавливайтесь резко после ускорения, крутите педали дальше."
        ]),
        // Running Intervals
        new(87,
        [
            "Jog easily for several minutes before the first fast part.",
            "Run the fast parts tall, with quick, light steps.",
            "Walk or jog until your breathing calms before the next one.",
            "Don't sprint the first one; keep all of them even."
        ],
        [
            "Перед первым ускорением несколько минут пробегите трусцой.",
            "В ускорениях держите корпус прямо, шаг частый и лёгкий.",
            "Между ними идите или бегите трусцой, пока дыхание не успокоится.",
            "Не срывайтесь в спринт сразу: все отрезки бегите ровно."
        ]),
        // Tempo Run
        new(88,
        [
            "Start with easy running, then settle into a firm, steady pace.",
            "Hold a pace where you can speak in short phrases only.",
            "Keep your shoulders loose and your steps quiet.",
            "Don't speed up early; hold the same pace to the end."
        ],
        [
            "Начните легко и постепенно выйдите на уверенный ровный темп.",
            "Держите темп, при котором можете говорить короткими фразами.",
            "Плечи свободны, шаг тихий.",
            "Не ускоряйтесь в начале: сохраните тот же темп до конца."
        ]),
        // Easy Run
        new(89,
        [
            "Start slower than you think you need.",
            "Keep a pace where you can chat in full sentences.",
            "Look ahead, relax your hands, and land softly under your body.",
            "Don't race your last run; walk a minute if you're breathless."
        ],
        [
            "Начните медленнее, чем хочется.",
            "Держите темп, при котором можно спокойно разговаривать.",
            "Смотрите вперёд, кисти расслаблены, ставьте стопу мягко под себя.",
            "Не гонитесь за прошлым результатом; если запыхались, пройдитесь минуту."
        ]),
        // Zone 2 Ride
        new(90,
        [
            "Set your saddle at about hip height and relax your grip.",
            "Ride at a steady effort where you can talk without gasping.",
            "Hold that effort the whole way; use an easier gear on hills.",
            "Don't push harder because it feels easy; easy is the plan."
        ],
        [
            "Поставьте седло примерно на высоту таза, руль держите свободно.",
            "Крутите ровно, так, чтобы можно было спокойно разговаривать.",
            "Сохраняйте усилие всю поездку, в горку включайте передачу легче.",
            "Не прибавляйте, если кажется слишком легко: так и задумано."
        ]),
        // Easy Walk
        new(91,
        [
            "Wear comfortable shoes and pick a flat, familiar route.",
            "Walk at a calm pace with your arms swinging freely.",
            "Keep your head up and your breathing quiet.",
            "Don't turn it into a workout; slow down if you start to puff."
        ],
        [
            "Наденьте удобную обувь и выберите ровный знакомый маршрут.",
            "Идите спокойно, руки двигаются свободно.",
            "Голова поднята, дыхание тихое.",
            "Не превращайте прогулку в тренировку: если запыхались, сбавьте шаг."
        ]),
        // Mobility Flow
        new(92,
        [
            "Take a mat and start with small, easy movements.",
            "Move each joint slowly through the range that feels comfortable.",
            "Match the movement to your breath and pause where it feels tight.",
            "Don't bounce or force a stretch."
        ],
        [
            "Возьмите коврик и начните с небольших лёгких движений.",
            "Двигайте каждым суставом медленно, в удобной амплитуде.",
            "Соединяйте движение с дыханием, задерживайтесь там, где туго.",
            "Не пружиньте и не тянитесь через силу."
        ]),
        // Yoga Flow
        new(93,
        [
            "Lay out a non-slip mat and stand with your feet grounded.",
            "Move from pose to pose, one breath for each change.",
            "Spread your fingers and press your palms down when you lean on them.",
            "Don't lock your elbows or knees in the poses."
        ],
        [
            "Постелите нескользящий коврик и устойчиво поставьте стопы.",
            "Переходите из позы в позу: одно движение на вдох, одно на выдох.",
            "В опоре на руки раскройте пальцы и прижимайте ладони.",
            "Не вставляйте локти и колени до упора."
        ]),
        // Slow Flow Yoga
        new(94,
        [
            "Have a block or cushion close for extra support.",
            "Stay in each pose for three to five slow breaths.",
            "Soften your shoulders and jaw as you breathe out.",
            "Don't hurry the change between poses."
        ],
        [
            "Положите рядом блок или подушку для опоры.",
            "Оставайтесь в каждой позе от трёх до пяти медленных дыханий.",
            "На выдохе расслабляйте плечи и челюсть.",
            "Не торопитесь при смене поз."
        ]),
        // Hip Opening Yoga
        new(95,
        [
            "Sit on a folded blanket so your hips feel supported.",
            "Ease into each pose and stop at a mild stretch in your hips.",
            "Stay there and let your breath get slower.",
            "Don't press your knees down; ease off if a knee hurts."
        ],
        [
            "Сядьте на сложенный плед, чтобы тазу было удобно.",
            "Плавно входите в позу до мягкого растяжения в бёдрах.",
            "Оставайтесь в ней и замедляйте дыхание.",
            "Не давите на колени; если колено болит, выйдите из позы."
        ]),
        // Vinyasa Flow
        new(96,
        [
            "Begin with a few slow rounds before you pick up the pace.",
            "Follow your breath and lower yourself with control.",
            "In plank, keep your stomach firm and shoulders over your wrists.",
            "Don't rush past your breath; rest on your knees when needed."
        ],
        [
            "Начните с нескольких медленных кругов, затем прибавьте темп.",
            "Двигайтесь за дыханием и опускайтесь подконтрольно.",
            "В планке живот собран, плечи над запястьями.",
            "Не сбивайте дыхание ради темпа: отдыхайте на коленях."
        ]),
        // Power Yoga
        new(97,
        [
            "Warm up your wrists, shoulders and hips first.",
            "Hold the strong poses with your legs working and your spine long.",
            "Breathe steadily even when the pose feels hard.",
            "Don't drop out of a pose; come down slowly."
        ],
        [
            "Сначала разомните запястья, плечи и бёдра.",
            "Держите силовые позы: ноги работают, спина вытянута.",
            "Дышите ровно, даже когда тяжело.",
            "Не падайте из позы, выходите из неё медленно."
        ]),
        // Yin Yoga
        new(98,
        [
            "Lie on your back, knees bent, arms out to the sides.",
            "Let both knees sink to one side and stay for a few minutes.",
            "Come back to the middle slowly, then do the other side.",
            "Don't force your knees down; a mild pull is enough."
        ],
        [
            "Лягте на спину, колени согнуты, руки разведены в стороны.",
            "Опустите оба колена в одну сторону и замрите на несколько минут.",
            "Медленно вернитесь в середину и повторите в другую сторону.",
            "Не давите колени к полу: хватит лёгкого натяжения."
        ]),
        // Restorative Yoga
        new(99,
        [
            "Place pillows or blankets under every part that needs support.",
            "Settle in until nothing in your body has to work.",
            "Stay five minutes or longer, with your eyes closed if you like.",
            "Don't look for a stretch here; comfort is the goal."
        ],
        [
            "Подложите подушки и пледы везде, где нужна опора.",
            "Устройтесь так, чтобы телу не приходилось напрягаться.",
            "Оставайтесь пять минут и дольше, можно с закрытыми глазами.",
            "Не ищите растяжения: главное здесь удобство."
        ]),
        // Pilates Flow
        new(100,
        [
            "Lie on a mat and gently draw your stomach in.",
            "Move slowly and breathe out on the hard part.",
            "Keep your middle still while your arms and legs move.",
            "Don't pull on your neck when your head is lifted."
        ],
        [
            "Лягте на коврик и мягко подтяните живот.",
            "Двигайтесь медленно, выдыхайте на усилии.",
            "Корпус неподвижен, двигаются руки и ноги.",
            "Не тяните себя за шею, когда голова поднята."
        ]),
        // Active Recovery Flow
        new(101,
        [
            "Pick light movements you enjoy and wear loose clothes.",
            "Keep moving gently for the whole session, without a rush.",
            "Keep the effort low enough to breathe through your nose.",
            "Don't add weight or speed today."
        ],
        [
            "Выберите лёгкие приятные движения и свободную одежду.",
            "Двигайтесь мягко и без спешки всё занятие.",
            "Усилие небольшое: дышать можно через нос.",
            "Не добавляйте сегодня вес и скорость."
        ]),
        // Breathing Reset
        new(102,
        [
            "Lie down or sit with one hand on your stomach.",
            "Breathe in through your nose for about four counts.",
            "Breathe out a little longer and let your shoulders drop.",
            "Don't force big breaths; stop if you feel dizzy."
        ],
        [
            "Лягте или сядьте, положите руку на живот.",
            "Вдыхайте носом примерно на четыре счёта.",
            "Выдыхайте чуть дольше и опускайте плечи.",
            "Не дышите через силу; если закружилась голова, остановитесь."
        ]),
        // Swimming
        new(103,
        [
            "Start with a few easy lengths in a stroke you know well.",
            "Stay long in the water, with your hips near the surface.",
            "Breathe out under water and take a calm breath above it.",
            "Don't lift your head high; rest at the wall when you tire."
        ],
        [
            "Начните с нескольких спокойных отрезков знакомым стилем.",
            "Вытягивайтесь в воде, таз держите у поверхности.",
            "Выдыхайте в воду, вдыхайте спокойно над водой.",
            "Не задирайте голову; если устали, отдохните у бортика."
        ]),
        // Dance Cardio
        new(104,
        [
            "Clear some floor space and wear shoes that don't stick.",
            "Learn the steps small first, then make them bigger.",
            "Land softly with your knees slightly bent.",
            "Don't twist on a planted foot; turn your whole body."
        ],
        [
            "Освободите место и наденьте обувь, которая не липнет к полу.",
            "Сначала разучите шаги без размаха, потом делайте их шире.",
            "Приземляйтесь мягко, колени чуть согнуты.",
            "Не скручивайтесь на прижатой стопе, поворачивайтесь всем телом."
        ]),
        // Floor Glute Bridge
        new(105,
        [
            "Lie on a mat or carpet, knees bent, feet hip-width apart.",
            "Keep your ribs down and lift your hips with your glutes.",
            "Lower slowly until your hips just touch the floor.",
            "Don't arch your lower back to get higher."
        ],
        [
            "Лягте на коврик, колени согнуты, стопы на ширине таза.",
            "Рёбра опущены, поднимайте таз силой ягодиц.",
            "Медленно опускайтесь, пока таз не коснётся пола.",
            "Не прогибайте поясницу, чтобы поднять таз выше."
        ]),
        // Slider Leg Curl
        new(106,
        [
            "Use proper sliders on a smooth floor and test the glide first.",
            "Lie down, heels on the sliders, and lift your hips into a bridge.",
            "Slide your legs out slowly, then pull your heels back in.",
            "Don't let your hips drop or your back arch; stop if you cramp."
        ],
        [
            "Возьмите специальные слайдеры и проверьте, как они скользят по полу.",
            "Лягте, пятки на слайдерах, и поднимите таз в мост.",
            "Медленно выпрямляйте ноги, затем подтягивайте пятки обратно.",
            "Не роняйте таз и не прогибайте спину; при судороге остановитесь."
        ]),
        // Bodyweight Squat
        new(107,
        [
            "Stand with your feet shoulder-width apart, arms out in front.",
            "Sit down as if onto a chair, knees following your toes.",
            "Push evenly through the whole foot to stand up.",
            "Don't let your heels lift or your chest drop."
        ],
        [
            "Поставьте стопы на ширине плеч, руки вытяните вперёд.",
            "Садитесь, как на стул, колени идут по линии носков.",
            "Вставайте, давя в пол всей стопой.",
            "Не отрывайте пятки и не роняйте грудь."
        ]),
        // Bodyweight Reverse Lunge
        new(108,
        [
            "Stand tall with your arms relaxed and space behind you.",
            "Step back and lower until both knees are well bent.",
            "Press through the front foot to return; its heel stays down.",
            "Don't push on your thigh with your hands."
        ],
        [
            "Встаньте прямо, руки свободно, сзади есть место.",
            "Шагните назад и опуститесь, сгибая оба колена.",
            "Возвращайтесь, отталкиваясь передней стопой; пятка на полу.",
            "Не упирайтесь руками в бедро."
        ]),
        // Bodyweight Split Squat
        new(109,
        [
            "Take a long split stance with both feet on the floor, no bench.",
            "Lower straight down, the back knee moving toward the floor.",
            "Keep the front heel down and finish all reps before switching sides.",
            "Don't let the front knee fall inward."
        ],
        [
            "Встаньте в длинный шаг: обе стопы на полу, без скамьи.",
            "Опускайтесь вертикально, заднее колено идёт к полу.",
            "Передняя пятка прижата; сделайте все повторения, затем смените ногу.",
            "Не заваливайте переднее колено внутрь."
        ]),
        // Resistance Band Row
        new(110,
        [
            "Fix the band to a secure anchor at mid-torso height; test it.",
            "Sit facing it, band tight, then pull your elbows past your ribs.",
            "Squeeze your upper back, shoulders low, and return slowly.",
            "Don't use a door or your foot as an anchor you haven't checked."
        ],
        [
            "Надёжно закрепите эспандер на уровне середины корпуса и проверьте крепление.",
            "Сядьте лицом к нему, натяните и тяните локти за линию рёбер.",
            "Сведите лопатки, плечи опущены, и медленно верните руки.",
            "Не цепляйте эспандер за дверь или стопу, если не проверили опору."
        ]),
        // Resistance Band Chest Press
        new(111,
        [
            "Fix the band to a secure anchor behind you at mid-chest height.",
            "Stand with one foot forward and press your hands straight ahead.",
            "Let the band bring your hands back slowly, shoulders low.",
            "Don't let the band pull you off balance; step closer if it does."
        ],
        [
            "Надёжно закрепите эспандер позади себя на уровне середины груди.",
            "Выставьте одну ногу вперёд и жмите руками прямо перед собой.",
            "Медленно возвращайте руки, плечи опущены.",
            "Не теряйте равновесие: если тянет назад, подойдите ближе к креплению."
        ]),
        // Resistance Band Biceps Curl
        new(112,
        [
            "Stand on the middle of the band, feet shoulder-width, ends in your hands.",
            "Keep your elbows by your ribs and curl your hands up.",
            "Lower slowly; the band pulls hardest at the top.",
            "Don't let the band slip; keep your whole foot on it."
        ],
        [
            "Встаньте на середину эспандера, стопы на ширине плеч, концы в руках.",
            "Локти у рёбер, сгибайте руки вверх.",
            "Опускайте медленно: сильнее всего эспандер тянет вверху.",
            "Следите, чтобы эспандер не выскользнул: прижимайте его всей стопой."
        ])
    ];

    private static readonly Dictionary<int, ExerciseCueEntry> Index = Entries.ToDictionary(entry => entry.ExerciseId);

    /// <summary>Every exercise with written cues, in catalog order.</summary>
    public static IReadOnlyList<ExerciseCueEntry> All => Entries;

    /// <summary>True when the app has its own cues for the exercise.</summary>
    public static bool Has(int exerciseId) => Index.ContainsKey(exerciseId);

    /// <summary>The cues to show, in the active language, for an exercise and the note its server record carries.</summary>
    public static IReadOnlyList<string> For(int exerciseId, string? serverNote) =>
        For(exerciseId, serverNote, LocalizationService.ActiveLanguage == LocalizationService.RussianLanguageCode);

    /// <summary>The written cues, with a server note the app has not seen shown first as its own cue. An exercise
    /// without written cues shows the server note, one cue per sentence.</summary>
    internal static IReadOnlyList<string> For(int exerciseId, string? serverNote, bool russian)
    {
        var note = serverNote?.Trim() ?? string.Empty;
        if (!Index.TryGetValue(exerciseId, out var entry))
            return note.Length == 0 ? [] : Sentences(UiTextCatalog.TranslateRuntimeText(note));

        var cues = russian ? entry.Russian : entry.English;
        return note.Length == 0 || ReplacedNotes.Contains(note)
            ? cues
            : [UiTextCatalog.TranslateRuntimeText(note), .. cues];
    }

    private static string[] Sentences(string text)
    {
        const StringSplitOptions clean = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        var lines = text.Split('\n', clean);
        return lines.Length > 1 ? lines : Regex.Split(text, @"(?<=[.!?])\s+");
    }
}
