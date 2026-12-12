-- run: select * from labelled_loops
create procedure labelled_loops returns (x integer, y integer)
as
declare variable i integer = 0;
declare variable j integer;
begin
  lp_o: while (i < 3) do
  begin
    i = i + 1;
    j = 0;
    lp_i: while (j < 3) do
    begin
      j = j + 1;
      if (j = 2) then continue lp_i;
      if (i = 2) then continue lp_o;
      if (i = 3 and j = 3) then leave lp_o;
      x = i;
      y = j;
      suspend;
    end
  end
end
