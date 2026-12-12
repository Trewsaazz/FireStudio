-- run: select * from grade(72)
create procedure grade (score integer) returns (g char(1))
as
begin
  if (score >= 50) then
  begin
    if (score >= 90) then
      g = 'A';
    else
    begin
      if (score >= 70) then g = 'B'; else g = 'C';
    end
  end
  else
    g = 'F';
  suspend;
end
