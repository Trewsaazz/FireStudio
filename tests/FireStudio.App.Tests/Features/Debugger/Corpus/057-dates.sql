-- run: select * from date_demo(date '2024-02-27')
create procedure date_demo (d date) returns (next_week date, days integer, ts timestamp)
as
begin
  next_week = dateadd(7 day to d);
  days = datediff(day from d to next_week);
  ts = cast(d as timestamp) + 0.5;
  suspend;
end
