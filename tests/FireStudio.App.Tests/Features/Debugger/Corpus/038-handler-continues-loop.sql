-- run: select * from tolerant_sum
create procedure tolerant_sum returns (total integer)
as
declare variable i integer = 0;
declare variable v integer;
begin
  total = 0;
  while (i < 5) do
  begin
    i = i + 1;
    begin
      v = 10 / (i - 3);
      total = total + v;
      when any do
        total = total + 1000;
    end
  end
  suspend;
end
