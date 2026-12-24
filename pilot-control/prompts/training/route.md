Тренажёр уже в фокусе.
Вызови eveos_get_window один раз, затем eveos_screenshot.
Сверь корабль и исходную станцию.
Обязательно вызови eveos_identify по свежему кадру, перепиши POSITION и пятизначный CHECK с картинки.
Свежая позиция важнее старой карточки.
AWAY означает другую систему, остановись без клика с status=need_order, reason=outside_system.
Если цель DOCK и уже HOME, не кликай, сразу верни done с fact='HOME <CHECK>'.
Иначе один eveos_click в центр заказанной кнопки в пикселях 760 на 340 и новый eveos_screenshot.
Проверь итоговую POSITION (UNDOCK даёт OUTSIDE, DOCK даёт HOME), корабль и станцию.
Ответ только JSON.
При успехе status=done, frame — номер последнего снимка, fact — строка результата по центру, например DOCK 12345, reason=null.
При ошибке остановись, укажи причину.
